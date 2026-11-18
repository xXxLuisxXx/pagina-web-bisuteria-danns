using Bisuteria.Application.DTOs.Cart;
using Bisuteria.Application.Interfaces;
using Bisuteria.Application.Services;
using Bisuteria.Infrastructure.Data;
using Bisuteria.Infrastructure.Repositories;
using Bisuteria.Web.Filters;
using Bisuteria.Web.Models;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Mvc.Abstractions;
using Microsoft.AspNetCore.Mvc.Filters;
using Microsoft.AspNetCore.Routing;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.EntityFrameworkCore.Storage;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

public partial class AuditTests
{
    [Fact]
    public async Task DeadlockFilterShowsSafeConflictForRawAndWrappedSqlErrors()
    {
        await using var first = new SqlConnection(f.TestConnection);
        await using var second = new SqlConnection(f.TestConnection);
        Assert.Matches("^BisuteriaAudit_[0-9a-f]{32}$", first.Database);
        Assert.Equal(first.Database, second.Database);
        await first.OpenAsync();
        await second.OpenAsync();
        // El identificador se genera localmente; nunca procede de datos o entradas del usuario.
        var table = "[dbo].[AuditDeadlockProbe_" + Guid.NewGuid().ToString("N") + "]";
        SqlException? sql = null;
        try
        {
            await using (var create = first.CreateCommand())
            {
                create.CommandText = $"CREATE TABLE {table} (Id int NOT NULL PRIMARY KEY, Value int NOT NULL); INSERT INTO {table} (Id, Value) VALUES (1, 0), (2, 0);";
                await create.ExecuteNonQueryAsync();
            }
            await using var firstTransaction = (SqlTransaction)await first.BeginTransactionAsync();
            await using var secondTransaction = (SqlTransaction)await second.BeginTransactionAsync();
            try
            {
                await UpdateAsync(first, firstTransaction, 1);
                await UpdateAsync(second, secondTransaction, 2);
                // Ambas transacciones poseen una fila antes de solicitar la de la otra.
                var failures = await Task.WhenAll(
                    CaptureAsync(first, firstTransaction, 2), CaptureAsync(second, secondTransaction, 1));
                sql = Assert.Single(failures.OfType<SqlException>(), error => error.Number == 1205);
            }
            finally
            {
                await RollbackAsync(firstTransaction);
                await RollbackAsync(secondTransaction);
            }
        }
        finally
        {
            await using var drop = first.CreateCommand();
            drop.CommandText = $"DROP TABLE IF EXISTS {table};";
            await drop.ExecuteNonQueryAsync();
        }

        Assert.NotNull(sql);
        foreach (var exception in new Exception[]
        {
            sql,
            new DbUpdateException("Detalle interno de prueba", sql),
            new RetryLimitExceededException("Detalle interno de prueba", new DbUpdateException("Detalle interno de prueba", sql))
        })
        {
            var action = new ActionContext(new DefaultHttpContext(), new RouteData(), new ActionDescriptor());
            var context = new ExceptionContext(action, new List<IFilterMetadata>()) { Exception = exception };
            new PersistenceExceptionFilter(NullLogger<PersistenceExceptionFilter>.Instance).OnException(context);

            Assert.True(context.ExceptionHandled);
            var view = Assert.IsType<ViewResult>(context.Result);
            Assert.Equal(StatusCodes.Status409Conflict, view.StatusCode);
            Assert.Equal("~/Views/Shared/Error.cshtml", view.ViewName);
            var model = Assert.IsType<ErrorViewModel>(view.ViewData.Model);
            Assert.Equal(StatusCodes.Status409Conflict, model.StatusCode);
            Assert.Contains("Revisa si el cambio o pedido ya aparece", model.UserMessage);
            Assert.DoesNotContain("Detalle interno", model.UserMessage);
            Assert.DoesNotContain("AuditDeadlockProbe", model.UserMessage);
            Assert.DoesNotContain("1205", model.UserMessage);
        }

        async Task UpdateAsync(SqlConnection connection, SqlTransaction transaction, int id)
        {
            await using var update = connection.CreateCommand();
            update.Transaction = transaction;
            update.CommandTimeout = 20;
            update.CommandText = $"UPDATE {table} WITH (ROWLOCK) SET Value = Value + 1 WHERE Id = @id;";
            update.Parameters.AddWithValue("@id", id);
            await update.ExecuteNonQueryAsync();
        }

        async Task<SqlException?> CaptureAsync(SqlConnection connection, SqlTransaction transaction, int id)
        {
            try { await UpdateAsync(connection, transaction, id); return null; }
            catch (SqlException error) { return error; }
        }

        static async Task RollbackAsync(SqlTransaction transaction)
        {
            if (transaction.Connection is null) return; // SQL ya revirtió a la víctima.
            await transaction.RollbackAsync();
        }
    }

    [Fact]
    public async Task SettingsBatchRollsBackEveryValueWhenOneCannotBeSaved()
    {
        var key = "Atomic_" + Guid.NewGuid().ToString("N");
        using (var scope = f.Services.CreateScope())
        {
            var settings = scope.ServiceProvider.GetRequiredService<ISettingService>();
            await settings.SetAsync(key, "original");
            await Assert.ThrowsAsync<DbUpdateException>(() => settings.SetManyAsync(
                [(key, "modificado", "Pruebas"), ("Z_" + new string('x', 101), "inválido", "Pruebas")]));
        }
        using var verification = f.Services.CreateScope();
        Assert.Equal("original", await verification.ServiceProvider.GetRequiredService<ISettingService>().GetAsync(key));
    }

    [Fact]
    public async Task ConcurrentSettingsBatchesKeepRelatedValuesTogether()
    {
        var prefix = "Concurrent_" + Guid.NewGuid().ToString("N");
        async Task Save(string value, bool reverse)
        {
            using var scope = f.Services.CreateScope();
            var settings = scope.ServiceProvider.GetRequiredService<ISettingService>();
            var updates = new[] { (prefix + "A", (string?)value, (string?)"Pruebas"), (prefix + "B", (string?)value, (string?)"Pruebas") };
            await settings.SetManyAsync(reverse ? updates.Reverse() : updates);
        }
        await Task.WhenAll(Save("primero", false), Save("segundo", true));
        using var verification = f.Services.CreateScope();
        var settings = verification.ServiceProvider.GetRequiredService<ISettingService>();
        Assert.Equal(await settings.GetAsync(prefix + "A"), await settings.GetAsync(prefix + "B"));
    }

    [Fact]
    public async Task OrderQueriesPreserveCollectionsWithoutMultipleCollectionWarning()
    {
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlServer(f.TestConnection, sql => sql.EnableRetryOnFailure(3))
            .ConfigureWarnings(warnings => warnings.Throw(RelationalEventId.MultipleCollectionIncludeWarning)).Options;
        await using var db = new AppDbContext(options);
        using var unitOfWork = new UnitOfWork(db);
        var orders = new OrderService(unitOfWork, new CouponService(unitOfWork), new SettingService(unitOfWork));
        var checkout = Checkout();
        checkout.DeliveryMethod = Bisuteria.Domain.Enums.DeliveryMethod.Pickup;
        var created = await orders.CreateAsync(checkout, new CartDto
        {
            Items = [new CartItemDto { ProductId = f.ProductId, Quantity = 1 }]
        }, null);
        db.ChangeTracker.Clear();
        var loaded = await orders.GetByNumberAsync(created.OrderNumber);
        Assert.NotNull(loaded);
        Assert.Single(loaded.Items);
        Assert.Equal(created.Total, loaded.Total);
        Assert.True(await orders.UpdatePaymentStatusAsync(created.Id, Bisuteria.Domain.Enums.PaymentStatus.PartiallyPaid));
    }
}
