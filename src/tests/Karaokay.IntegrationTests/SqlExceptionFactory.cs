using System.Reflection;
using Microsoft.Data.SqlClient;

namespace Karaokay.IntegrationTests;

/// <summary>
/// Test-only factory for a real <see cref="SqlException"/> carrying an Azure SQL transient error
/// number. Microsoft.Data.SqlClient exposes neither the error collection nor the exception
/// constructor publicly, so this mirrors what EF Core's own test suites do: construct an internal
/// <see cref="SqlError"/>, add it to an internal <see cref="SqlErrorCollection"/>, and invoke the
/// internal <c>SqlException.CreateException</c> factory. Keep all reflection here.
/// </summary>
internal static class SqlExceptionFactory
{
    private static readonly ConstructorInfo ErrorConstructor = typeof(SqlError).GetConstructor(
        BindingFlags.NonPublic | BindingFlags.Instance,
        binder: null,
        [typeof(int), typeof(byte), typeof(byte), typeof(string), typeof(string), typeof(string), typeof(int), typeof(Exception)],
        modifiers: null)
        ?? throw new InvalidOperationException("SqlError's internal constructor shape changed.");

    private static readonly MethodInfo CollectionAdd = typeof(SqlErrorCollection).GetMethod(
        "Add",
        BindingFlags.NonPublic | BindingFlags.Instance)
        ?? throw new InvalidOperationException("SqlErrorCollection.Add is no longer available.");

    private static readonly MethodInfo CreateException = typeof(SqlException).GetMethod(
        "CreateException",
        BindingFlags.NonPublic | BindingFlags.Static,
        binder: null,
        [typeof(SqlErrorCollection), typeof(string)],
        modifiers: null)
        ?? throw new InvalidOperationException("SqlException.CreateException's shape changed.");

    public static SqlException Create(int number, string message)
    {
        var error = (SqlError)ErrorConstructor.Invoke(
        [
            number,
            (byte)1,
            (byte)16,
            "localhost",
            message,
            string.Empty,
            0,
            null,
        ]);

        var errors = (SqlErrorCollection)Activator.CreateInstance(
            typeof(SqlErrorCollection),
            nonPublic: true)!;
        CollectionAdd.Invoke(errors, [error]);

        return (SqlException)CreateException.Invoke(null, [errors, "16.0.0"])!;
    }
}
