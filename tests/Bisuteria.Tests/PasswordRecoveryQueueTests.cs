using Bisuteria.Web.Services;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

public sealed class PasswordRecoveryQueueTests
{
    [Fact]
    public async Task UnavailableQueuePausesBetweenAttemptsAndStopsWithoutWaitingForRetry()
    {
        var scopes = new UnavailableScopeFactory();
        using var worker = new PasswordRecoveryQueue(scopes, new ConfigurationBuilder().Build(),
            NullLogger<PasswordRecoveryQueue>.Instance, new TestEnvironment(), new EphemeralDataProtectionProvider());
        await worker.StartAsync(CancellationToken.None);
        try
        {
            await scopes.FirstAttempt.Task.WaitAsync(TimeSpan.FromSeconds(3));
            // El fallo es inmediato: sin pausa el contador crecería continuamente durante este intervalo.
            await Task.Delay(150);
            Assert.Equal(1, scopes.Attempts);
            await worker.StopAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(2));
            Assert.Equal(1, scopes.Attempts);
        }
        finally
        {
            await worker.StopAsync(CancellationToken.None).WaitAsync(TimeSpan.FromSeconds(3));
        }
    }

    private sealed class UnavailableScopeFactory : IServiceScopeFactory
    {
        private int _attempts;
        public int Attempts => Volatile.Read(ref _attempts);
        public TaskCompletionSource FirstAttempt { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        public IServiceScope CreateScope()
        {
            Interlocked.Increment(ref _attempts);
            FirstAttempt.TrySetResult();
            throw new InvalidOperationException("Servicio de prueba no disponible.");
        }
    }
}
