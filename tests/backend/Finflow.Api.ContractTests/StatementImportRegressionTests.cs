using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json.Nodes;

namespace Finflow.Api.ContractTests;

public sealed class StatementImportRegressionTests
{
    [Fact]
    public async Task OfxConcurrentPreviewAndConfirm_KeepSingleBatchAndApplyShopeeRefundOnlyOnce()
    {
        var api = new FinflowApiClient();
        using var client = await api.CreateAuthenticatedClientAsync();
        var suffix = Guid.NewGuid().ToString("N");
        var card = await api.CreateAccountAsync(client, suffix, isCreditCard: true);
        var category = await api.CreateCategoryAsync(client, suffix);

        var previous = Ofx("20261004000000", "-8.00", "outubro", "Compra anterior");
        var previousPreview = await Upload(previous);
        await Review(previousPreview["items"]!.AsArray().Single()!, category);
        using (var response = await Confirm(BatchId(previousPreview))) response.EnsureSuccessStatusCode();
        Assert.Equal(8m, Total(await Invoice(10)));

        var purchase = Ofx("20261104000000", "-15.00", "shopee-compra", "Shopee");
        var refund = Ofx("20261107000000", "15.00", "shopee-estorno", "Estorno Shopee");
        var concurrent = await Task.WhenAll(Upload(purchase + refund), Upload(purchase + refund, "copia.ofx"));
        var batchId = BatchId(concurrent[0]);
        Assert.Equal(batchId, BatchId(concurrent[1]));
        var items = concurrent[0]["items"]!.AsArray();
        Assert.Equal(2, items.Count);
        Assert.Empty((await Invoice(11))["transactions"]!.AsArray());

        await Review(items.Single(item => item!["externalId"]!.GetValue<string>() == "shopee-compra")!, category);
        using (var response = await Confirm(batchId))
        {
            response.EnsureSuccessStatusCode();
            var partial = await api.ReadObjectAsync(response);
            Assert.Equal("pending", partial["batch"]!["batch"]!["status"]!.GetValue<string>());
            Assert.Equal(1, partial["createdCount"]!.GetValue<int>());
        }
        Assert.Equal(15m, Total(await Invoice(11)));
        var refundItem = items.Single(item => item!["externalId"]!.GetValue<string>() == "shopee-estorno")!;
        Assert.Equal("card_refund", refundItem["reportingKind"]!.GetValue<string>());
        await Review(refundItem);

        var confirmations = await Task.WhenAll(Confirm(batchId), Confirm(batchId));
        try
        {
            Assert.Single(confirmations, response => response.StatusCode == HttpStatusCode.OK);
            Assert.Single(confirmations, response => response.StatusCode == HttpStatusCode.Conflict);
        }
        finally { foreach (var response in confirmations) response.Dispose(); }

        var overlap = await Upload(refund + refund, "sobreposicao.ofx");
        Assert.Equal(2, overlap["batch"]!["duplicateCount"]!.GetValue<int>());
        using (var response = await Confirm(BatchId(overlap)))
        {
            response.EnsureSuccessStatusCode();
            Assert.Equal(0, (await api.ReadObjectAsync(response))["createdCount"]!.GetValue<int>());
        }

        var invoice = await Invoice(11);
        Assert.Equal(0m, Total(invoice));
        var confirmed = invoice["transactions"]!.AsArray();
        Assert.Equal(2, confirmed.Count);
        var credit = Assert.Single(confirmed, item => item!["externalId"]!.GetValue<string>() == "shopee-estorno")!;
        Assert.Equal(15m, credit["amount"]!.GetValue<decimal>());
        Assert.False(credit["isTransfer"]!.GetValue<bool>());
        Assert.True(credit["excludeFromReports"]!.GetValue<bool>());
        Assert.Equal(8m, Total(await Invoice(10)));

        async Task<JsonObject> Upload(string lines, string name = "extrato.ofx")
        {
            using var form = new MultipartFormDataContent();
            form.Add(new StringContent($"<OFX><BANKTRANLIST>{lines}</BANKTRANLIST></OFX>", Encoding.UTF8), "file", name);
            using var response = await client.PostAsync($"import/upload?accountId={card}", form);
            response.EnsureSuccessStatusCode();
            return await api.ReadObjectAsync(response);
        }

        async Task Review(JsonNode item, int? categoryId = null)
        {
            using var response = await client.PostAsJsonAsync($"import/items/{item["id"]!.GetValue<int>()}/resolve", new { categoryId });
            response.EnsureSuccessStatusCode();
        }

        Task<HttpResponseMessage> Confirm(int id) => client.PostAsync($"import/batches/{id}/confirm", null);

        async Task<JsonObject> Invoice(int month)
        {
            using var response = await client.GetAsync($"transactions/invoice?accountId={card}&month={month}&year=2026");
            response.EnsureSuccessStatusCode();
            return await api.ReadObjectAsync(response);
        }
    }

    private static int BatchId(JsonObject preview) => preview["batch"]!["id"]!.GetValue<int>();

    private static decimal Total(JsonObject invoice) => invoice["total"]!.GetValue<decimal>();

    private static string Ofx(string date, string amount, string id, string memo) =>
        $"<STMTTRN><DTPOSTED>{date}</DTPOSTED><TRNAMT>{amount}</TRNAMT><FITID>{id}</FITID><MEMO>{memo}</MEMO></STMTTRN>";
}
