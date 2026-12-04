using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging.Abstractions;

namespace Finflow.Api.LogicTests;

public class FinancialCoreLogicTests
{
    [Fact]
    public async Task PaidExpense_ReducesRealBalance_WhilePendingExpenseDoesNot()
    {
        var (db, finance) = TestContextFactory.Create();
        var (bank, _, expenseCategory, _) = await TestContextFactory.SeedFinanceBaseAsync(db);
        var controller = new TransactionsController(db, finance);
        TestContextFactory.AttachUser(controller);

        await controller.PostTransaction(new UpsertTransactionDto
        {
            Description = "Despesa paga",
            Amount = 100m,
            Type = "Expense",
            Paid = true,
            CategoryId = expenseCategory.Id,
            AccountId = bank.Id,
            Date = DateTime.UtcNow
        });

        await controller.PostTransaction(new UpsertTransactionDto
        {
            Description = "Despesa pendente",
            Amount = 50m,
            Type = "Expense",
            Paid = false,
            CategoryId = expenseCategory.Id,
            AccountId = bank.Id,
            Date = DateTime.UtcNow
        });

        var snapshot = await finance.BuildUserSnapshotAsync(1, DateTime.UtcNow);
        var bankSnapshot = snapshot.AccountSnapshots.Single(s => s.AccountId == bank.Id);

        Assert.Equal(900m, bankSnapshot.RealBalance);
        Assert.Equal(850m, bankSnapshot.PendingBalance);
    }

    [Fact]
    public async Task PaidIncome_IncreasesRealBalance_WhilePendingIncomeDoesNot()
    {
        var (db, finance) = TestContextFactory.Create();
        var (bank, _, _, incomeCategory) = await TestContextFactory.SeedFinanceBaseAsync(db);
        var controller = new TransactionsController(db, finance);
        TestContextFactory.AttachUser(controller);

        await controller.PostTransaction(new UpsertTransactionDto
        {
            Description = "Receita paga",
            Amount = 200m,
            Type = "Income",
            Paid = true,
            CategoryId = incomeCategory.Id,
            AccountId = bank.Id,
            Date = DateTime.UtcNow
        });

        await controller.PostTransaction(new UpsertTransactionDto
        {
            Description = "Receita pendente",
            Amount = 80m,
            Type = "Income",
            Paid = false,
            CategoryId = incomeCategory.Id,
            AccountId = bank.Id,
            Date = DateTime.UtcNow
        });

        var snapshot = await finance.BuildUserSnapshotAsync(1, DateTime.UtcNow);
        var bankSnapshot = snapshot.AccountSnapshots.Single(s => s.AccountId == bank.Id);

        Assert.Equal(1200m, bankSnapshot.RealBalance);
        Assert.Equal(1280m, bankSnapshot.PendingBalance);
    }

    [Theory]
    [InlineData("Checking")]
    [InlineData("Investment")]
    public async Task Transfer_MovesMoneyBetweenAccounts_WithoutCreatingExternalIncomeOrExpense(string targetType)
    {
        var (db, finance) = TestContextFactory.Create();
        var bankA = new Account { UserId = 1, Name = "Conta A", Type = "Checking", InitialBalance = 1000m, CurrentBalance = 1000m };
        var bankB = new Account { UserId = 1, Name = "Conta B", Type = targetType, InitialBalance = 200m, CurrentBalance = 200m };
        db.Accounts.AddRange(bankA, bankB);
        await db.SaveChangesAsync();

        var controller = new TransactionsController(db, finance);
        TestContextFactory.AttachUser(controller);

        var result = await controller.Transfer(new TransferDto
        {
            FromAccountId = bankA.Id,
            ToAccountId = bankB.Id,
            Amount = 150m,
            Date = DateTime.UtcNow
        });

        Assert.IsType<OkObjectResult>(result);

        var snapshot = await finance.BuildUserSnapshotAsync(1, DateTime.UtcNow);
        Assert.Equal(850m, snapshot.AccountSnapshots.Single(s => s.AccountId == bankA.Id).RealBalance);
        Assert.Equal(350m, snapshot.AccountSnapshots.Single(s => s.AccountId == bankB.Id).RealBalance);
        Assert.All(snapshot.Transactions, t => Assert.True(t.IsTransfer));
        Assert.DoesNotContain(snapshot.Transactions, ReportingPolicy.IsOperational);
    }

    [Fact]
    public async Task EditingTransfer_UpdatesBothSides_AndDeletingTransfer_RemovesBothSides()
    {
        var (db, finance) = TestContextFactory.Create();
        var bankA = new Account { UserId = 1, Name = "Conta A", Type = "Checking", InitialBalance = 1000m, CurrentBalance = 1000m };
        var bankB = new Account { UserId = 1, Name = "Conta B", Type = "Checking", InitialBalance = 500m, CurrentBalance = 500m };
        db.Accounts.AddRange(bankA, bankB);
        await db.SaveChangesAsync();

        var controller = new TransactionsController(db, finance);
        TestContextFactory.AttachUser(controller);

        await controller.Transfer(new TransferDto
        {
            FromAccountId = bankA.Id,
            ToAccountId = bankB.Id,
            Amount = 150m,
            Date = DateTime.UtcNow
        });

        var transferExpense = await db.Transactions.SingleAsync(t => t.Type == "Expense" && t.IsTransfer);
        var updatedDate = DateTime.UtcNow.AddDays(2);

        var updateResult = await controller.PutTransaction(transferExpense.Id, new UpsertTransactionDto
        {
            Id = transferExpense.Id,
            Description = "Transferencia editada",
            Amount = 225m,
            Type = "Expense",
            AccountId = bankA.Id,
            Date = updatedDate,
            Paid = false
        });

        Assert.IsType<NoContentResult>(updateResult);

        var pair = await db.Transactions
            .Where(t => t.TransferGroupId == transferExpense.TransferGroupId)
            .OrderBy(t => t.Type)
            .ToListAsync();

        Assert.Equal(2, pair.Count);
        Assert.All(pair, transaction => Assert.Equal(225m, transaction.Amount));
        Assert.All(pair, transaction => Assert.Equal(updatedDate.ToUniversalTime(), transaction.Date));
        Assert.All(pair, transaction => Assert.True(transaction.Paid));

        var deleteResult = await controller.DeleteTransaction(transferExpense.Id, false);
        Assert.IsType<NoContentResult>(deleteResult);
        Assert.Empty(await db.Transactions.ToListAsync());
    }

    [Fact]
    public async Task TransferOperation_WithOrphanedPair_ReturnsConflict()
    {
        var (db, finance) = TestContextFactory.Create();
        var bank = new Account { UserId = 1, Name = "Conta A", Type = "Checking", InitialBalance = 1000m, CurrentBalance = 1000m };
        db.Accounts.Add(bank);
        await db.SaveChangesAsync();

        db.Transactions.Add(new Transaction
        {
            UserId = 1,
            AccountId = bank.Id,
            Amount = 100m,
            Type = "Expense",
            Description = "Transferencia para conta/cartao",
            Date = DateTime.UtcNow,
            Paid = true,
            IsTransfer = true,
            TransferGroupId = "broken-transfer"
        });
        await db.SaveChangesAsync();

        var transaction = await db.Transactions.SingleAsync();
        var controller = new TransactionsController(db, finance);
        TestContextFactory.AttachUser(controller);

        var deleteResult = await controller.DeleteTransaction(transaction.Id, false);
        Assert.IsType<ConflictObjectResult>(deleteResult);
    }

    [Fact]
    public async Task CreditCardPurchase_ChangesInvoiceButNotBankBalance_AndInvoicePaymentLowersLiability()
    {
        var (db, finance) = TestContextFactory.Create();
        var (bank, card, expenseCategory, _) = await TestContextFactory.SeedFinanceBaseAsync(db);
        var transactions = new TransactionsController(db, finance);
        TestContextFactory.AttachUser(transactions);

        await transactions.PostTransaction(new UpsertTransactionDto
        {
            Description = "Compra no cartao",
            Amount = 120m,
            Type = "Expense",
            Paid = true,
            CategoryId = expenseCategory.Id,
            AccountId = card.Id,
            Date = DateTime.UtcNow
        });

        var invoiceResult = await transactions.GetInvoiceSummary(card.Id, DateTime.UtcNow.Month, DateTime.UtcNow.Year);
        var invoiceJson = TestContextFactory.ToJsonElement(invoiceResult.Value!);
        Assert.Equal(120m, invoiceJson.GetProperty("total").GetDecimal());

        var snapshotAfterPurchase = await finance.BuildUserSnapshotAsync(1, DateTime.UtcNow);
        Assert.Equal(1000m, snapshotAfterPurchase.AccountSnapshots.Single(s => s.AccountId == bank.Id).RealBalance);
        Assert.Equal(120m, snapshotAfterPurchase.AccountSnapshots.Single(s => s.AccountId == card.Id).OutstandingLiability);

        await transactions.Transfer(new TransferDto
        {
            FromAccountId = bank.Id,
            ToAccountId = card.Id,
            Amount = 120m,
            Date = DateTime.UtcNow
        });

        var snapshotAfterPayment = await finance.BuildUserSnapshotAsync(1, DateTime.UtcNow);
        Assert.Equal(880m, snapshotAfterPayment.AccountSnapshots.Single(s => s.AccountId == bank.Id).RealBalance);
        Assert.Equal(0m, snapshotAfterPayment.AccountSnapshots.Single(s => s.AccountId == card.Id).OutstandingLiability);
    }

    [Fact]
    public async Task Purchase_OnClosingDay_FallsIntoNextInvoiceCycle()
    {
        var (db, finance) = TestContextFactory.Create();
        var expenseCategory = new Category
        {
            UserId = 1,
            Name = "Despesa Teste",
            Type = "Expense",
            Icon = "EX",
            Color = "#111111"
        };

        var card = new Account
        {
            UserId = 1,
            Name = "Cartao Principal",
            Type = "Checking",
            IsCreditCard = true,
            InitialBalance = 0m,
            CurrentBalance = 0m,
            ClosingDay = 31,
            DueDay = 7,
            CreditLimit = 5000m
        };

        db.Categories.Add(expenseCategory);
        db.Accounts.Add(card);
        await db.SaveChangesAsync();

        db.Transactions.AddRange(
            new Transaction
            {
                UserId = 1,
                AccountId = card.Id,
                CategoryId = expenseCategory.Id,
                Description = "Compra antes do fechamento",
                Amount = 100m,
                Type = "Expense",
                Paid = true,
                Date = new DateTime(2026, 6, 29, 12, 0, 0, DateTimeKind.Utc)
            },
            new Transaction
            {
                UserId = 1,
                AccountId = card.Id,
                CategoryId = expenseCategory.Id,
                Description = "Compra no dia do fechamento",
                Amount = 16.99m,
                Type = "Expense",
                Paid = true,
                Date = new DateTime(2026, 6, 30, 8, 32, 0, DateTimeKind.Utc)
            });
        await db.SaveChangesAsync();

        Assert.Equal(100m, finance.CalculateInvoiceAmount(card, await db.Transactions.ToListAsync(), 6, 2026));
        Assert.Equal(16.99m, finance.CalculateInvoiceAmount(card, await db.Transactions.ToListAsync(), 7, 2026));
    }

    [Fact]
    public async Task InvoiceAmount_IncludesPassThroughCardPurchaseButExcludesInvoiceSettlement()
    {
        var (db, finance) = TestContextFactory.Create();
        var (_, card, expenseCategory, incomeCategory) = await TestContextFactory.SeedFinanceBaseAsync(db);
        card.ClosingDay = 25;
        card.DueDay = 7;
        await db.SaveChangesAsync();

        var invoiceWindow = finance.GetInvoiceWindow(card, 9, 2026);
        db.Transactions.AddRange(
            new Transaction
            {
                UserId = 1,
                AccountId = card.Id,
                CategoryId = expenseCategory.Id,
                Description = "Compra para terceiro reembolsada",
                Amount = 10.89m,
                Type = "Expense",
                Paid = true,
                Date = invoiceWindow.StartDate.AddDays(1),
                ReportingKind = ReportingKinds.PassThrough,
                ExcludeFromReports = true
            },
            new Transaction
            {
                UserId = 1,
                AccountId = card.Id,
                CategoryId = incomeCategory.Id,
                Description = "Pagamento da fatura",
                Amount = 10.89m,
                Type = "Income",
                Paid = true,
                IsTransfer = true,
                TransferGroupId = "invoice-settlement",
                Date = invoiceWindow.StartDate.AddDays(2),
                ReportingKind = ReportingKinds.InvoicePayment,
                ExcludeFromReports = true
            });
        await db.SaveChangesAsync();

        Assert.Equal(10.89m, finance.CalculateInvoiceAmount(card, await db.Transactions.ToListAsync(), 9, 2026));

        var controller = new TransactionsController(db, finance);
        TestContextFactory.AttachUser(controller);
        var invoiceResult = await controller.GetInvoiceSummary(card.Id, 9, 2026);
        var invoice = TestContextFactory.ToJsonElement(invoiceResult.Value!);
        Assert.Equal(10.89m, invoice.GetProperty("total").GetDecimal());
        Assert.Single(invoice.GetProperty("transactions").EnumerateArray());
    }

    [Fact]
    public async Task CreditCardInstallmentInProgress_CreatesOnlyRemainingParcels_WithCorrectSequence()
    {
        var (db, finance) = TestContextFactory.Create();
        var (_, card, expenseCategory, _) = await TestContextFactory.SeedFinanceBaseAsync(db);
        var transactions = new TransactionsController(db, finance);
        TestContextFactory.AttachUser(transactions);
        var baseDate = new DateTime(2026, 6, 30, 12, 0, 0, DateTimeKind.Utc);
        var julyWindow = finance.GetInvoiceWindow(card, 7, 2026);
        var augustWindow = finance.GetInvoiceWindow(card, 8, 2026);
        var septemberWindow = finance.GetInvoiceWindow(card, 9, 2026);

        var result = await transactions.PostTransaction(new UpsertTransactionDto
        {
            Description = "Revisao da moto - Moto Facil Yamaha",
            Amount = 71.73m,
            Type = "Expense",
            Paid = true,
            CategoryId = expenseCategory.Id,
            AccountId = card.Id,
            Date = baseDate,
            InstallmentNumber = 3,
            TotalInstallments = 6
        });

        Assert.IsType<CreatedAtActionResult>(result.Result);

        var created = await db.Transactions
            .Where(t => t.AccountId == card.Id)
            .OrderBy(t => t.Date)
            .ToListAsync();

        Assert.Equal(4, created.Count);
        Assert.Collection(created,
            first =>
            {
                Assert.Equal("Revisao da moto - Moto Facil Yamaha (3/6)", first.Description);
                Assert.Equal(baseDate, first.Date);
            },
            second =>
            {
                Assert.Equal("Revisao da moto - Moto Facil Yamaha (4/6)", second.Description);
                Assert.Equal(julyWindow.CloseDate.AddHours(12), second.Date);
            },
            third =>
            {
                Assert.Equal("Revisao da moto - Moto Facil Yamaha (5/6)", third.Description);
                Assert.Equal(augustWindow.CloseDate.AddHours(12), third.Date);
            },
            fourth =>
            {
                Assert.Equal("Revisao da moto - Moto Facil Yamaha (6/6)", fourth.Description);
                Assert.Equal(septemberWindow.CloseDate.AddHours(12), fourth.Date);
            });

        Assert.Single(created.Select(t => t.InstallmentId).Distinct());
    }

    [Fact]
    public async Task EditingInstallmentSeries_RecalculatesExistingSequence_FromEditedParcel()
    {
        var (db, finance) = TestContextFactory.Create();
        var (_, card, expenseCategory, _) = await TestContextFactory.SeedFinanceBaseAsync(db);
        var transactions = new TransactionsController(db, finance);
        TestContextFactory.AttachUser(transactions);
        var originalDate = new DateTime(2026, 6, 30, 12, 0, 0, DateTimeKind.Utc);
        var julyWindow = finance.GetInvoiceWindow(card, 7, 2026);
        var augustWindow = finance.GetInvoiceWindow(card, 8, 2026);
        var septemberWindow = finance.GetInvoiceWindow(card, 9, 2026);

        await transactions.PostTransaction(new UpsertTransactionDto
        {
            Description = "Curso de pilotagem",
            Amount = 50m,
            Type = "Expense",
            Paid = true,
            CategoryId = expenseCategory.Id,
            AccountId = card.Id,
            Date = originalDate,
            InstallmentNumber = 3,
            TotalInstallments = 6
        });

        var anchor = await db.Transactions.SingleAsync(t => t.Description == "Curso de pilotagem (3/6)");
        var updateResult = await transactions.PutTransaction(anchor.Id, new UpsertTransactionDto
        {
            Id = anchor.Id,
            Description = "Curso de pilotagem premium",
            Amount = 75m,
            Type = "Expense",
            Paid = true,
            CategoryId = expenseCategory.Id,
            AccountId = card.Id,
            Date = originalDate,
            InstallmentNumber = 2,
            TotalInstallments = 5,
            ApplyToSeries = true
        });

        Assert.IsType<NoContentResult>(updateResult);

        var updated = await db.Transactions
            .Where(t => t.AccountId == card.Id)
            .OrderBy(t => t.Date)
            .ToListAsync();

        Assert.Collection(updated,
            first =>
            {
                Assert.Equal("Curso de pilotagem premium (2/5)", first.Description);
                Assert.Equal(75m, first.Amount);
                Assert.Equal(originalDate, first.Date);
            },
            second =>
            {
                Assert.Equal("Curso de pilotagem premium (3/5)", second.Description);
                Assert.Equal(julyWindow.CloseDate.AddHours(12), second.Date);
            },
            third =>
            {
                Assert.Equal("Curso de pilotagem premium (4/5)", third.Description);
                Assert.Equal(augustWindow.CloseDate.AddHours(12), third.Date);
            },
            fourth =>
            {
                Assert.Equal("Curso de pilotagem premium (5/5)", fourth.Description);
                Assert.Equal(septemberWindow.CloseDate.AddHours(12), fourth.Date);
            });
    }

    [Fact]
    public async Task CreditCardInstallments_OnClosingBoundary_DoNotStackInSameInvoice()
    {
        var (db, finance) = TestContextFactory.Create();
        var expenseCategory = new Category
        {
            UserId = 1,
            Name = "Despesa Teste",
            Type = "Expense",
            Icon = "EX",
            Color = "#111111"
        };

        var card = new Account
        {
            UserId = 1,
            Name = "Cartao Principal",
            Type = "Checking",
            IsCreditCard = true,
            InitialBalance = 0m,
            CurrentBalance = 0m,
            ClosingDay = 31,
            DueDay = 7,
            CreditLimit = 5000m
        };

        db.Categories.Add(expenseCategory);
        db.Accounts.Add(card);
        await db.SaveChangesAsync();

        var controller = new TransactionsController(db, finance);
        TestContextFactory.AttachUser(controller);

        var result = await controller.PostTransaction(new UpsertTransactionDto
        {
            Description = "Compra parcelada",
            Amount = 71.73m,
            Type = "Expense",
            Paid = true,
            CategoryId = expenseCategory.Id,
            AccountId = card.Id,
            Date = new DateTime(2026, 6, 30, 8, 32, 0, DateTimeKind.Utc),
            InstallmentNumber = 3,
            TotalInstallments = 6
        });

        Assert.IsType<CreatedAtActionResult>(result.Result);

        var created = await db.Transactions
            .Where(t => t.AccountId == card.Id)
            .OrderBy(t => t.Date)
            .ToListAsync();

        Assert.Collection(created,
            first => Assert.Equal(new DateTime(2026, 6, 30, 8, 32, 0, DateTimeKind.Utc), first.Date),
            second => Assert.Equal(new DateTime(2026, 7, 31, 8, 32, 0, DateTimeKind.Utc), second.Date),
            third => Assert.Equal(new DateTime(2026, 8, 31, 8, 32, 0, DateTimeKind.Utc), third.Date),
            fourth => Assert.Equal(new DateTime(2026, 9, 30, 8, 32, 0, DateTimeKind.Utc), fourth.Date));

        var allTransactions = await db.Transactions.ToListAsync();
        Assert.Equal(71.73m, finance.CalculateInvoiceAmount(card, allTransactions, 7, 2026));
        Assert.Equal(71.73m, finance.CalculateInvoiceAmount(card, allTransactions, 8, 2026));
        Assert.Equal(71.73m, finance.CalculateInvoiceAmount(card, allTransactions, 9, 2026));
        Assert.Equal(71.73m, finance.CalculateInvoiceAmount(card, allTransactions, 10, 2026));
    }

    [Fact]
    public async Task EditingSingleInstallment_UpdatesOnlyCurrentParcel_AndPreservesSuffix()
    {
        var (db, finance) = TestContextFactory.Create();
        var (_, card, expenseCategory, _) = await TestContextFactory.SeedFinanceBaseAsync(db);
        var transactions = new TransactionsController(db, finance);
        TestContextFactory.AttachUser(transactions);
        var originalDate = new DateTime(2026, 6, 30, 12, 0, 0, DateTimeKind.Utc);

        await transactions.PostTransaction(new UpsertTransactionDto
        {
            Description = "Curso de pilotagem",
            Amount = 50m,
            Type = "Expense",
            Paid = true,
            CategoryId = expenseCategory.Id,
            AccountId = card.Id,
            Date = originalDate,
            InstallmentNumber = 3,
            TotalInstallments = 6
        });

        var anchor = await db.Transactions.SingleAsync(t => t.Description == "Curso de pilotagem (3/6)");
        var updateResult = await transactions.PutTransaction(anchor.Id, new UpsertTransactionDto
        {
            Id = anchor.Id,
            Description = "Curso de pilotagem ajustado",
            Amount = 82m,
            Type = "Expense",
            Paid = true,
            CategoryId = expenseCategory.Id,
            AccountId = card.Id,
            Date = originalDate.AddDays(1),
            ApplyToSeries = false
        });

        Assert.IsType<NoContentResult>(updateResult);

        var updated = await db.Transactions
            .Where(t => t.AccountId == card.Id)
            .OrderBy(t => t.Date)
            .ToListAsync();

        Assert.Equal(4, updated.Count);
        Assert.Contains(updated, t => t.Description == "Curso de pilotagem ajustado (3/6)" && t.Amount == 82m && t.Date == originalDate.AddDays(1));
        Assert.Contains(updated, t => t.Description == "Curso de pilotagem (4/6)" && t.Amount == 50m);
        Assert.Contains(updated, t => t.Description == "Curso de pilotagem (5/6)" && t.Amount == 50m);
        Assert.Contains(updated, t => t.Description == "Curso de pilotagem (6/6)" && t.Amount == 50m);
    }

    [Fact]
    public async Task RecurringFuture_AppearsInProjection_ButNotInRealBalance_AndDoesNotDuplicateGeneration()
    {
        var (db, finance) = TestContextFactory.Create();
        var (bank, _, expenseCategory, _) = await TestContextFactory.SeedFinanceBaseAsync(db);
        var recurring = new RecurringController(db, finance);
        TestContextFactory.AttachUser(recurring);

        var nextMonth = DateTime.UtcNow.AddMonths(1);
        var createResult = await recurring.PostRecurring(new RecurringTransaction
        {
            Description = "Academia",
            Amount = 90m,
            Type = "Expense",
            DayOfMonth = 5,
            Active = true,
            CategoryId = expenseCategory.Id,
            AccountId = bank.Id
        });
        Assert.IsType<CreatedAtActionResult>(createResult.Result);

        var projectionResult = await recurring.GetProjection(3, nextMonth.Month, nextMonth.Year);
        var projectionObject = Assert.IsType<OkObjectResult>(projectionResult);
        var projectionJson = TestContextFactory.ToJsonElement(projectionObject.Value!);
        Assert.Equal(1000m, projectionJson.GetProperty("startBalance").GetDecimal());
        Assert.Equal(90m, projectionJson.GetProperty("items")[0].GetProperty("expense").GetDecimal());

        var snapshotBeforeGenerate = await finance.BuildUserSnapshotAsync(1, DateTime.UtcNow);
        Assert.Equal(1000m, snapshotBeforeGenerate.AccountSnapshots.Single(s => s.AccountId == bank.Id).RealBalance);

        var generateFirst = await recurring.GenerateTransactions(nextMonth.Month, nextMonth.Year);
        var generateSecond = await recurring.GenerateTransactions(nextMonth.Month, nextMonth.Year);
        var secondJson = TestContextFactory.ToJsonElement(((OkObjectResult)generateSecond).Value!);

        Assert.Equal("0 transacoes geradas.", secondJson.GetProperty("message").GetString());
    }

    [Fact]
    public async Task Projection_IgnoresInternalTransferBetweenOwnAccounts_InIncomeAndExpense()
    {
        var (db, finance) = TestContextFactory.Create();
        var bankA = new Account { UserId = 1, Name = "Conta A", Type = "Checking", InitialBalance = 1000m, CurrentBalance = 1000m };
        var bankB = new Account { UserId = 1, Name = "Conta B", Type = "Checking", InitialBalance = 200m, CurrentBalance = 200m };
        db.Accounts.AddRange(bankA, bankB);
        await db.SaveChangesAsync();

        var nextMonth = DateTime.UtcNow.AddMonths(1);
        var transferGroupId = Guid.NewGuid().ToString("N");
        db.Transactions.AddRange(
            new Transaction
            {
                UserId = 1,
                AccountId = bankA.Id,
                Amount = 300m,
                Type = "Expense",
                Description = "Transferencia para conta/cartao",
                Date = nextMonth,
                Paid = true,
                IsTransfer = true,
                TransferGroupId = transferGroupId
            },
            new Transaction
            {
                UserId = 1,
                AccountId = bankB.Id,
                Amount = 300m,
                Type = "Income",
                Description = "Recebido de transferencia",
                Date = nextMonth,
                Paid = true,
                IsTransfer = true,
                TransferGroupId = transferGroupId
            });
        await db.SaveChangesAsync();

        var projection = finance.BuildProjection(
            await db.Accounts.AsNoTracking().ToListAsync(),
            await db.Transactions.AsNoTracking().ToListAsync(),
            [],
            DateTime.UtcNow,
            nextMonth.Month,
            nextMonth.Year,
            1);

        var firstMonth = projection.Items.Single();
        Assert.Equal(0m, firstMonth.Income);
        Assert.Equal(0m, firstMonth.Expense);
        Assert.Equal(0m, firstMonth.TransferImpact);
        Assert.Equal(0m, firstMonth.Net);
    }

    [Fact]
    public async Task MonthlyBudgets_DoNotOverwriteOtherMonths()
    {
        var (db, _) = TestContextFactory.Create();
        var (_, _, expenseCategory, _) = await TestContextFactory.SeedFinanceBaseAsync(db);
        var controller = new BudgetsController(db);
        TestContextFactory.AttachUser(controller);

        await controller.PostBudget(new BudgetsController.UpsertBudgetDto
        {
            CategoryId = expenseCategory.Id,
            Amount = 500m,
            Month = 7,
            Year = 2026
        });

        await controller.PostBudget(new BudgetsController.UpsertBudgetDto
        {
            CategoryId = expenseCategory.Id,
            Amount = 900m,
            Month = 8,
            Year = 2026
        });

        var july = Assert.IsType<ActionResult<IEnumerable<Budget>>>(await controller.GetBudgets(7, 2026));
        var august = Assert.IsType<ActionResult<IEnumerable<Budget>>>(await controller.GetBudgets(8, 2026));

        Assert.Equal(500m, Assert.Single(july.Value!).Amount);
        Assert.Equal(900m, Assert.Single(august.Value!).Amount);
    }

    [Fact]
    public async Task GoalsCrud_ReturnsProgress_AndSuggestedContribution()
    {
        var (db, _) = TestContextFactory.Create();
        var (bank, _, _, _) = await TestContextFactory.SeedFinanceBaseAsync(db);
        var controller = new GoalsController(db);
        TestContextFactory.AttachUser(controller);
        var targetDate = DateTime.UtcNow.AddMonths(4);

        var createResult = await controller.PostGoal(
            new GoalsController.UpsertFinancialGoalDto(
                "Reserva",
                "Saving",
                1200m,
                300m,
                targetDate,
                150m,
                "Active",
                bank.Id,
                "Meta de teste"),
            CancellationToken.None);

        var created = Assert.IsType<CreatedAtActionResult>(createResult.Result);
        var payload = Assert.IsType<GoalsController.FinancialGoalDto>(created.Value);
        Assert.Equal(25m, payload.ProgressPercent);
        Assert.Equal(900m, payload.RemainingAmount);
        Assert.NotNull(payload.SuggestedMonthlyContribution);

        var list = await controller.GetGoals(CancellationToken.None);
        var listed = Assert.Single(list.Value!);
        Assert.Equal("Reserva", listed.Name);
        Assert.Equal(bank.Id, listed.LinkedAccountId);

        var updateResult = await controller.PutGoal(
            listed.Id,
            new GoalsController.UpsertFinancialGoalDto(
                "Reserva atualizada",
                "Saving",
                1200m,
                1200m,
                targetDate,
                0m,
                "Completed",
                bank.Id,
                null),
            CancellationToken.None);

        Assert.IsType<NoContentResult>(updateResult);
        Assert.Equal("Completed", (await controller.GetGoals(CancellationToken.None)).Value!.Single().Status);

        var deleteResult = await controller.DeleteGoal(listed.Id, CancellationToken.None);
        Assert.IsType<NoContentResult>(deleteResult);
        Assert.Empty((await controller.GetGoals(CancellationToken.None)).Value!);
    }

    [Fact]
    public async Task FreeToSpend_ConsidersIncome_Recurring_Budgets_Goals_AndCards()
    {
        var (db, finance) = TestContextFactory.Create();
        var (bank, card, expenseCategory, incomeCategory) = await TestContextFactory.SeedFinanceBaseAsync(db);
        var dashboard = new DashboardSummaryController(db, finance, NullLogger<DashboardSummaryController>.Instance);
        TestContextFactory.AttachUser(dashboard);
        var monthDate = new DateTime(2026, 7, 2, 12, 0, 0, DateTimeKind.Utc);

        db.Transactions.AddRange(
            new Transaction
            {
                UserId = 1,
                AccountId = bank.Id,
                CategoryId = incomeCategory.Id,
                Description = "Salario",
                Amount = 1000m,
                Type = "Income",
                Paid = true,
                Date = monthDate
            },
            new Transaction
            {
                UserId = 1,
                AccountId = card.Id,
                CategoryId = expenseCategory.Id,
                Description = "Compra cartao",
                Amount = 80m,
                Type = "Expense",
                Paid = true,
                Date = monthDate
            });

        db.RecurringTransactions.AddRange(
            new RecurringTransaction
            {
                UserId = 1,
                AccountId = bank.Id,
                CategoryId = incomeCategory.Id,
                Description = "Renda extra",
                Amount = 300m,
                Type = "Income",
                DayOfMonth = 10,
                Active = true
            },
            new RecurringTransaction
            {
                UserId = 1,
                AccountId = bank.Id,
                CategoryId = expenseCategory.Id,
                Description = "Internet",
                Amount = 150m,
                Type = "Expense",
                DayOfMonth = 15,
                Active = true
            });

        db.Budgets.Add(new Budget
        {
            UserId = 1,
            CategoryId = expenseCategory.Id,
            Amount = 250m,
            Month = 7,
            Year = 2026,
            IsEssential = true
        });

        db.FinancialGoals.Add(new FinancialGoal
        {
            UserId = 1,
            Name = "Reserva",
            GoalType = "Saving",
            TargetAmount = 5000m,
            CurrentAmount = 1000m,
            MonthlyContribution = 100m,
            Status = "Active"
        });

        await db.SaveChangesAsync();

        var result = await dashboard.GetFreeToSpend(7, 2026, CancellationToken.None);
        var ok = Assert.IsType<OkObjectResult>(result);
        var json = TestContextFactory.ToJsonElement(ok.Value!);

        Assert.Equal(720m, json.GetProperty("freeToSpendAmount").GetDecimal());
        Assert.Equal(1000m, json.GetProperty("confirmedIncome").GetDecimal());
        Assert.Equal(300m, json.GetProperty("predictedIncome").GetDecimal());
        Assert.Equal(150m, json.GetProperty("recurringExpenses").GetDecimal());
        Assert.Equal(250m, json.GetProperty("essentialBudgets").GetDecimal());
        Assert.Equal(100m, json.GetProperty("goalsContribution").GetDecimal());
        Assert.Equal(80m, json.GetProperty("cardInvoices").GetDecimal());
    }

    [Fact]
    public async Task DashboardSummary_ReturnsNextOpenInvoice_WithNearestFutureDueDate()
    {
        var (db, finance) = TestContextFactory.Create();
        var (_, card, expenseCategory, _) = await TestContextFactory.SeedFinanceBaseAsync(db);
        var dashboard = new DashboardSummaryController(db, finance, NullLogger<DashboardSummaryController>.Instance);
        TestContextFactory.AttachUser(dashboard);
        var now = DateTime.UtcNow;
        var currentWindow = finance.GetInvoiceWindow(card, now.Month, now.Year);
        var nextReference = now.Month == 12 ? (Month: 1, Year: now.Year + 1) : (Month: now.Month + 1, Year: now.Year);
        var nextWindow = finance.GetInvoiceWindow(card, nextReference.Month, nextReference.Year);

        db.Transactions.AddRange(
            new Transaction
            {
                UserId = 1,
                AccountId = card.Id,
                CategoryId = expenseCategory.Id,
                Description = "Compra do proximo vencimento",
                Amount = 50m,
                Type = "Expense",
                Paid = true,
                Date = currentWindow.StartDate.AddDays(1)
            },
            new Transaction
            {
                UserId = 1,
                AccountId = card.Id,
                CategoryId = expenseCategory.Id,
                Description = "Compra do vencimento seguinte",
                Amount = 80m,
                Type = "Expense",
                Paid = true,
                Date = nextWindow.StartDate.AddDays(1)
            });
        await db.SaveChangesAsync();

        var result = await dashboard.GetSummary(now.Month, now.Year, CancellationToken.None);
        var ok = Assert.IsType<OkObjectResult>(result);
        var json = TestContextFactory.ToJsonElement(ok.Value!);
        var nextInvoice = json.GetProperty("nextOpenInvoice");

        Assert.Equal(card.Name, nextInvoice.GetProperty("accountName").GetString());
        Assert.Equal(50m, nextInvoice.GetProperty("amount").GetDecimal());
        Assert.Equal(currentWindow.DueDate, nextInvoice.GetProperty("dueDate").GetDateTime());
        Assert.Equal(now.Month, nextInvoice.GetProperty("referenceMonth").GetInt32());
        Assert.Equal(now.Year, nextInvoice.GetProperty("referenceYear").GetInt32());
    }

    [Fact]
    public async Task ImportingInvoicePayment_CreatesTransferInsteadOfFalseIncome()
    {
        var (db, finance) = TestContextFactory.Create();
        var (bank, card, expenseCategory, _) = await TestContextFactory.SeedFinanceBaseAsync(db);

        db.Transactions.Add(new Transaction
        {
            UserId = 1,
            AccountId = card.Id,
            CategoryId = expenseCategory.Id,
            Description = "Compra anterior",
            Amount = 100m,
            Type = "Expense",
            Paid = true,
            Date = DateTime.UtcNow.AddDays(-2)
        });
        await db.SaveChangesAsync();
        await finance.RecalculateAccountBalancesAsync(1);

        var controller = new ImportController(db, finance);
        TestContextFactory.AttachUser(controller);

        var csv = "Data,Valor,Ignorar,Descricao\n" +
                  $"{DateTime.UtcNow:dd/MM/yyyy},-100,x,Pagamento de fatura";
        var stream = new MemoryStream(Encoding.UTF8.GetBytes(csv));
        IFormFile file = new FormFile(stream, 0, stream.Length, "file", "extrato.csv");

        var result = await controller.UploadStatement(file, bank.Id, CancellationToken.None);
        var preview = TestContextFactory.ToJsonElement(Assert.IsType<OkObjectResult>(result).Value!);
        Assert.Equal(1, preview.GetProperty("importedCount").GetInt32());
        Assert.Equal(0, preview.GetProperty("manualReviewCount").GetInt32());
        Assert.Single(await db.Transactions.ToListAsync());

        var batchId = preview.GetProperty("batch").GetProperty("id").GetInt32();
        var confirmed = TestContextFactory.ToJsonElement(Assert.IsType<OkObjectResult>(await controller.Confirm(batchId, CancellationToken.None)).Value!);
        Assert.Equal(1, confirmed.GetProperty("createdCount").GetInt32());

        var snapshot = await finance.BuildUserSnapshotAsync(1, DateTime.UtcNow);
        Assert.Equal(900m, snapshot.AccountSnapshots.Single(s => s.AccountId == bank.Id).RealBalance);
        Assert.Equal(0m, snapshot.AccountSnapshots.Single(s => s.AccountId == card.Id).OutstandingLiability);
        Assert.DoesNotContain(snapshot.Transactions, t => t.AccountId == bank.Id && t.Type == "Income" && !t.IsTransfer);
        var payment = snapshot.Transactions.Where(t => t.ReportingKind == ReportingKinds.InvoicePayment).ToList();
        Assert.Equal(2, payment.Count);
        Assert.All(payment, t =>
        {
            Assert.True(t.IsTransfer);
            Assert.True(t.ExcludeFromReports);
            Assert.False(string.IsNullOrWhiteSpace(t.TransferGroupId));
        });
        Assert.Single(payment.Select(t => t.TransferGroupId).Distinct());
        Assert.Contains(payment, t => t.AccountId == bank.Id && t.Type == "Expense");
        Assert.Contains(payment, t => t.AccountId == card.Id && t.Type == "Income");
    }

    [Fact]
    public async Task ImportingInvoicePayment_WithExplicitKnownCard_SelectsThatCard()
    {
        var (db, finance) = TestContextFactory.Create();
        var (bank, card, _, _) = await TestContextFactory.SeedFinanceBaseAsync(db);
        db.Accounts.Add(new Account
        {
            UserId = 1,
            Name = "Cartao Secundario",
            Type = "Checking",
            IsCreditCard = true,
            CreditLimit = 3000m,
            ClosingDay = 20,
            DueDay = 10
        });
        await db.SaveChangesAsync();

        var controller = new ImportController(db, finance);
        TestContextFactory.AttachUser(controller);
        var csv = "Data,Valor,Ignorar,Descricao\n" +
                  $"{DateTime.UtcNow:dd/MM/yyyy},-80,x,Pagamento de fatura Cartao Principal";
        var stream = new MemoryStream(Encoding.UTF8.GetBytes(csv));
        IFormFile file = new FormFile(stream, 0, stream.Length, "file", "extrato.csv");

        var result = await controller.UploadStatement(file, bank.Id, CancellationToken.None);
        var payload = TestContextFactory.ToJsonElement(Assert.IsType<OkObjectResult>(result).Value!);
        var item = payload.GetProperty("items").EnumerateArray().Single();

        Assert.Equal(0, payload.GetProperty("manualReviewCount").GetInt32());
        Assert.Equal(card.Id, item.GetProperty("targetAccountId").GetInt32());
        Assert.Equal(ReportingKinds.InvoicePayment, item.GetProperty("reportingKind").GetString());
        Assert.Empty(await db.Transactions.ToListAsync());
    }

    [Fact]
    public async Task ImportingInvoicePayment_WithMultipleCardsAndAmbiguousDescription_CreatesManualReview()
    {
        var (db, finance) = TestContextFactory.Create();
        var (bank, card, expenseCategory, _) = await TestContextFactory.SeedFinanceBaseAsync(db);
        db.Accounts.Add(new Account
        {
            UserId = 1,
            Name = "Cartao Secundario",
            Type = "Checking",
            IsCreditCard = true,
            CreditLimit = 3000m,
            ClosingDay = 20,
            DueDay = 10
        });
        db.Transactions.Add(new Transaction
        {
            UserId = 1,
            AccountId = card.Id,
            CategoryId = expenseCategory.Id,
            Description = "Compra anterior",
            Amount = 80m,
            Type = "Expense",
            Paid = true,
            Date = DateTime.UtcNow.AddDays(-2)
        });
        await db.SaveChangesAsync();

        var controller = new ImportController(db, finance);
        TestContextFactory.AttachUser(controller);
        var csv = "Data,Valor,Ignorar,Descricao\n" +
                  $"{DateTime.UtcNow:dd/MM/yyyy},-80,x,Pagamento de fatura";
        var stream = new MemoryStream(Encoding.UTF8.GetBytes(csv));
        IFormFile file = new FormFile(stream, 0, stream.Length, "file", "extrato.csv");

        var result = await controller.UploadStatement(file, bank.Id, CancellationToken.None);
        var payload = TestContextFactory.ToJsonElement(((OkObjectResult)result).Value!);

        Assert.Equal(1, payload.GetProperty("manualReviewCount").GetInt32());
        var reviewItem = payload.GetProperty("items").EnumerateArray().Single();
        Assert.Equal(ImportItemStatuses.NeedsReview, reviewItem.GetProperty("status").GetString());
        Assert.Equal("Pagamento de fatura sem cartao inequivoco.", reviewItem.GetProperty("reason").GetString());
        Assert.DoesNotContain(await db.Transactions.ToListAsync(), t => t.IsTransfer && t.AccountId == bank.Id && t.Amount == 80m);
    }

    [Fact]
    public async Task ImportingInvoicePayment_WithoutExistingCard_CreatesManualReviewWithoutProvisioning()
    {
        var (db, finance) = TestContextFactory.Create();
        var bank = new Account
        {
            UserId = 1,
            Name = "Nubank",
            Type = "Checking",
            InitialBalance = 1000m,
            CurrentBalance = 1000m
        };
        db.Accounts.Add(bank);
        await db.SaveChangesAsync();

        var controller = new ImportController(db, finance);
        TestContextFactory.AttachUser(controller);

        var csv = "Data,Valor,Ignorar,Descricao\n" +
                  $"{DateTime.UtcNow:dd/MM/yyyy},-80,x,Pagamento de fatura";
        var stream = new MemoryStream(Encoding.UTF8.GetBytes(csv));
        IFormFile file = new FormFile(stream, 0, stream.Length, "file", "extrato.csv");

        var result = await controller.UploadStatement(file, bank.Id, CancellationToken.None);
        var payload = TestContextFactory.ToJsonElement(((OkObjectResult)result).Value!);

        Assert.Equal(1, payload.GetProperty("manualReviewCount").GetInt32());
        Assert.False(await db.Accounts.AnyAsync(a => a.IsCreditCard));
        Assert.Empty(await db.Transactions.ToListAsync());
    }

    [Fact]
    public async Task ImportingChargeback_OnCreditCard_ReducesLiability_ForTotalAndPartialReversal()
    {
        var (db, finance) = TestContextFactory.Create();
        var (_, card, expenseCategory, _) = await TestContextFactory.SeedFinanceBaseAsync(db);
        db.Transactions.Add(new Transaction
        {
            UserId = 1,
            AccountId = card.Id,
            CategoryId = expenseCategory.Id,
            Description = "Compra original",
            Amount = 150m,
            Type = "Expense",
            Paid = true,
            Date = new DateTime(2026, 11, 3, 0, 0, 0, DateTimeKind.Utc)
        });
        await db.SaveChangesAsync();

        var controller = new ImportController(db, finance);
        TestContextFactory.AttachUser(controller);

        async Task ReviewAndConfirmRefundAsync(string amount, string description, int day)
        {
            var csv = $"Data;Valor;Descricao\n{day:00}/11/2026;{amount};{description}";
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(csv));
            IFormFile file = new FormFile(stream, 0, stream.Length, "file", "extrato.csv");
            var preview = TestContextFactory.ToJsonElement(Assert.IsType<OkObjectResult>(await controller.UploadStatement(file, card.Id, default)).Value!);
            var item = preview.GetProperty("items").EnumerateArray().Single();
            Assert.Equal(ImportItemStatuses.NeedsReview, item.GetProperty("status").GetString());
            Assert.Equal(ReportingKinds.CardRefund, item.GetProperty("reportingKind").GetString());
            Assert.DoesNotContain(await db.Transactions.ToListAsync(), t => t.Description == description);
            Assert.IsType<OkObjectResult>(await controller.Resolve(item.GetProperty("id").GetInt32(), new ResolveImportItemRequest(), default));
            Assert.IsType<OkObjectResult>(await controller.Confirm(preview.GetProperty("batch").GetProperty("id").GetInt32(), default));
        }

        var asOf = new DateTime(2026, 11, 20, 0, 0, 0, DateTimeKind.Utc);
        await ReviewAndConfirmRefundAsync("50,00", "Estorno parcial compra original", 6);
        var afterPartial = await finance.BuildUserSnapshotAsync(1, asOf);
        Assert.Equal(100m, afterPartial.AccountSnapshots.Single(s => s.AccountId == card.Id).OutstandingLiability);
        Assert.Equal(100m, finance.CalculateInvoiceAmount(card, afterPartial.Transactions, 11, 2026));

        await ReviewAndConfirmRefundAsync("100,00", "Estorno restante compra original", 9);
        var afterTotal = await finance.BuildUserSnapshotAsync(1, asOf);
        Assert.Equal(0m, afterTotal.AccountSnapshots.Single(s => s.AccountId == card.Id).OutstandingLiability);
        Assert.Equal(0m, finance.CalculateInvoiceAmount(card, afterTotal.Transactions, 11, 2026));
        Assert.DoesNotContain(afterTotal.Transactions, t => t.Type == "Income" && ReportingPolicy.IsOperational(t));
    }

    [Fact]
    public async Task ImportingSameStatementTwice_DoesNotDuplicateTransactions()
    {
        var (db, finance) = TestContextFactory.Create();
        var (bank, _, expenseCategory, _) = await TestContextFactory.SeedFinanceBaseAsync(db);
        var controller = new ImportController(db, finance);
        TestContextFactory.AttachUser(controller);

        var csv = "Data;Valor;Descricao\n12/11/2026;-42,50;Compra QA";

        async Task<System.Text.Json.JsonElement> UploadAsync()
        {
            using var stream = new MemoryStream(Encoding.UTF8.GetBytes(csv));
            IFormFile file = new FormFile(stream, 0, stream.Length, "file", "extrato.csv");
            var response = Assert.IsType<OkObjectResult>(await controller.UploadStatement(file, bank.Id, default));
            return TestContextFactory.ToJsonElement(response.Value!);
        }

        var first = await UploadAsync();
        var batchId = first.GetProperty("batch").GetProperty("id").GetInt32();
        var item = first.GetProperty("items").EnumerateArray().Single();
        Assert.Empty(await db.Transactions.ToListAsync());
        Assert.IsType<OkObjectResult>(await controller.Resolve(item.GetProperty("id").GetInt32(), new ResolveImportItemRequest { CategoryId = expenseCategory.Id }, default));
        Assert.IsType<OkObjectResult>(await controller.Confirm(batchId, default));
        var retried = await UploadAsync();
        Assert.Equal(batchId, retried.GetProperty("batch").GetProperty("id").GetInt32());
        Assert.IsType<ConflictObjectResult>(await controller.Confirm(batchId, default));

        var transaction = Assert.Single(await db.Transactions.Where(t => t.AccountId == bank.Id && t.Description == "Compra QA").ToListAsync());
        Assert.Equal(42.50m, transaction.Amount);
        Assert.Single(await db.ImportBatches.ToListAsync());
    }

    [Fact]
    public async Task ImportingXlsxWithInlineTextAndEmptyCells_PreservesAmountAndColumnPositions()
    {
        var (db, finance) = TestContextFactory.Create();
        var (bank, _, expense, _) = await TestContextFactory.SeedFinanceBaseAsync(db);
        var controller = new ImportController(db, finance);
        TestContextFactory.AttachUser(controller);
        using var bytes = new MemoryStream();
        using (var archive = new System.IO.Compression.ZipArchive(bytes, System.IO.Compression.ZipArchiveMode.Create, leaveOpen: true))
        using (var sheet = new StreamWriter(archive.CreateEntry("xl/worksheets/sheet1.xml").Open()))
        {
            await sheet.WriteAsync("""
                <worksheet xmlns="http://schemas.openxmlformats.org/spreadsheetml/2006/main"><sheetData>
                  <row r="1"><c r="A1" t="inlineStr"><is><t>Data</t></is></c><c r="B1" t="inlineStr"><is><t>Valor</t></is></c><c r="D1" t="inlineStr"><is><t>Descrição</t></is></c></row>
                  <row r="2"><c r="A2" t="inlineStr"><is><t>08/11/2026</t></is></c><c r="B2"><v>-25.75</v></c><c r="D2" t="inlineStr"><is><t>Compra sintética</t></is></c></row>
                </sheetData></worksheet>
                """);
        }
        bytes.Position = 0;
        var form = new FormFile(bytes, 0, bytes.Length, "file", "sintetico.xlsx");
        var preview = TestContextFactory.ToJsonElement(Assert.IsType<OkObjectResult>(await controller.UploadStatement(form, bank.Id, default)).Value!);
        Assert.Empty(await db.Transactions.ToListAsync());
        var item = preview.GetProperty("items").EnumerateArray().Single();
        Assert.IsType<OkObjectResult>(await controller.Resolve(item.GetProperty("id").GetInt32(), new ResolveImportItemRequest { CategoryId = expense.Id }, default));
        Assert.IsType<OkObjectResult>(await controller.Confirm(preview.GetProperty("batch").GetProperty("id").GetInt32(), default));
        Assert.Equal(25.75m, (await db.Transactions.SingleAsync()).Amount);
        var balances = await finance.BuildUserSnapshotAsync(1, new DateTime(2026, 11, 9, 0, 0, 0, DateTimeKind.Utc));
        Assert.Equal(974.25m, balances.AccountSnapshots.Single(snapshot => snapshot.AccountId == bank.Id).RealBalance);
    }

    [Fact]
    public async Task CsvEntriesWithoutBankId_WithSameMemoAndOppositeSigns_AreNotDuplicates()
    {
        var (db, finance) = TestContextFactory.Create();
        var (_, card, _, _) = await TestContextFactory.SeedFinanceBaseAsync(db);
        var service = new StatementImportService(db, finance);
        var charge = await Preview("-15,00");
        var refund = await Preview("15,00");
        Assert.Equal(-15m, charge.Batch.Items.Single().SignedAmount);
        var refundItem = Assert.Single(refund.Batch.Items);
        Assert.Equal(15m, refundItem.SignedAmount);
        Assert.Equal(ImportItemStatuses.NeedsReview, refundItem.Status);
        Assert.Equal(ReportingKinds.CardRefund, refundItem.ReportingKind);

        Task<StatementImportPreview> Preview(string amount) => service.PreviewAsync(
            new StatementImportRequest(1, card.Id, "sintetico.csv", Encoding.UTF8.GetBytes($"Data;Valor;Descricao\n07/11/2026;{amount};Estorno Shopee")), default);
    }

    [Fact]
    public async Task UnrecognizedCardCredit_DoesNotFollowHighConfidenceIncomeRule()
    {
        var (db, finance) = TestContextFactory.Create();
        var (_, card, _, incomeCategory) = await TestContextFactory.SeedFinanceBaseAsync(db);
        db.CategorizationRules.Add(new CategorizationRule
        {
            UserId = 1,
            TextPattern = "Shopee",
            Type = "Income",
            CategoryId = incomeCategory.Id,
            Priority = 100,
            Confidence = 1m
        });
        await db.SaveChangesAsync();

        var service = new StatementImportService(db, finance);
        var csv = "Data;Valor;Descricao\n07/11/2026;15,00;Credito Shopee";
        var preview = await service.PreviewAsync(
            new StatementImportRequest(1, card.Id, "sintetico.csv", Encoding.UTF8.GetBytes(csv)), default);
        var item = Assert.Single(preview.Batch.Items);

        Assert.Equal(ImportItemStatuses.NeedsReview, item.Status);
        Assert.Equal("Income", item.ResolvedType);
        Assert.Equal(ReportingKinds.Normal, item.ReportingKind);
        Assert.Null(item.CategoryId);
        Assert.Empty(await db.Transactions.ToListAsync());
    }

    [Fact]
    public async Task ConfirmingPostedInstallment_PreservesItsAmountAndDoesNotCreateFutureCharges()
    {
        var (db, finance) = TestContextFactory.Create();
        var (_, card, expense, _) = await TestContextFactory.SeedFinanceBaseAsync(db);
        var controller = new ImportController(db, finance);
        TestContextFactory.AttachUser(controller);
        using var stream = new MemoryStream(Encoding.UTF8.GetBytes("Data;Valor;Descricao\n07/11/2026;-30,00;Compra teste 3/5"));
        var file = new FormFile(stream, 0, stream.Length, "file", "sintetico.csv");
        var preview = TestContextFactory.ToJsonElement(Assert.IsType<OkObjectResult>(await controller.UploadStatement(file, card.Id, default)).Value!);
        var item = preview.GetProperty("items").EnumerateArray().Single();
        Assert.Equal(3, item.GetProperty("installmentNumber").GetInt32());
        Assert.IsType<OkObjectResult>(await controller.Resolve(item.GetProperty("id").GetInt32(), new ResolveImportItemRequest { CategoryId = expense.Id }, default));
        Assert.IsType<OkObjectResult>(await controller.Confirm(preview.GetProperty("batch").GetProperty("id").GetInt32(), default));
        var transaction = await db.Transactions.SingleAsync();
        Assert.Equal("Compra teste (3/5)", transaction.Description);
        Assert.Equal(30m, transaction.Amount);
        Assert.Equal(30m, finance.CalculateInvoiceAmount(card, [transaction], 11, 2026));
        Assert.Equal(0m, finance.CalculateInvoiceAmount(card, [transaction], 12, 2026));
    }
}
