using Npgsql;

namespace MyFinance.API.Data;

internal static class LocalQaDatabase
{
    public const string ControlDatabase = "postgres";
    public const string HttpDatabase = "finflow_qa_http";
    public const string ProofHeader = "X-FinFlow-QA-Proof";

    public static async Task<NpgsqlConnectionStringBuilder> VerifyAsync(string connectionString, string database, string proof, CancellationToken ct)
    {
        var target = new NpgsqlConnectionStringBuilder(connectionString);
        if (target.Host != "127.0.0.1" || target.Database != database || target.Username != "finflow_qa_runner"
            || string.IsNullOrWhiteSpace(target.Password) || !Guid.TryParseExact(proof, "N", out _))
            throw new InvalidOperationException("QA exige um PostgreSQL local com banco, papel e credencial dedicados.");

        var control = new NpgsqlConnectionStringBuilder(target.ConnectionString)
        {
            Database = ControlDatabase,
            Pooling = false
        };
        await using var connection = new NpgsqlConnection(control.ConnectionString);
        await connection.OpenAsync(ct);
        await using var command = new NpgsqlCommand("SELECT proof FROM finflow_qa.instance WHERE inet_server_addr() = inet '127.0.0.1'", connection);
        if (!string.Equals(await command.ExecuteScalarAsync(ct) as string, proof, StringComparison.Ordinal))
            throw new InvalidOperationException("A instância PostgreSQL não tem a identificação deste QA.");
        return target;
    }
}
