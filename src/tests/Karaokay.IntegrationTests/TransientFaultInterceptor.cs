using System.Data.Common;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace Karaokay.IntegrationTests;

/// <summary>
/// Throws a real Azure SQL transient <c>SqlException</c> for the first N reader executions, then
/// lets the command through. Used to prove the configured execution strategy retries through the
/// free-tier wake window.
/// </summary>
internal sealed class TransientFaultInterceptor(int errorNumber, int failuresBeforeSuccess)
    : DbCommandInterceptor
{
    private int _remaining = failuresBeforeSuccess;
    private int _attempts;

    public int Attempts => Volatile.Read(ref _attempts);

    public override InterceptionResult<DbDataReader> ReaderExecuting(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<DbDataReader> result)
    {
        ThrowIfFaulting();
        return result;
    }

    public override ValueTask<InterceptionResult<DbDataReader>> ReaderExecutingAsync(
        DbCommand command,
        CommandEventData eventData,
        InterceptionResult<DbDataReader> result,
        CancellationToken cancellationToken = default)
    {
        ThrowIfFaulting();
        return ValueTask.FromResult(result);
    }

    private void ThrowIfFaulting()
    {
        Interlocked.Increment(ref _attempts);
        if (Interlocked.Decrement(ref _remaining) >= 0)
        {
            throw SqlExceptionFactory.Create(
                errorNumber,
                $"Simulated Azure SQL transient error {errorNumber}.");
        }
    }
}
