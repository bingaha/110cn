using System.Text.Json;
using Serve100.Infrastructure.Storage;

namespace Serve100.Tests;

internal static class MySqlConnectionTests
{
    public static IEnumerable<(string, Func<Task>)> Cases()
    {
        yield return ("MySQL connection requires an explicit endpoint IP and hides supplied secrets", Configuration);
        yield return ("MySQL storage rejects server versions without the supported schema contract", Version);
        yield return ("MySQL test profiles reject production identities and malformed inputs without disclosing secrets", Profiles);
    }

    private static async Task Profiles()
    {
        string directory = Path.Combine(Program.Work, "mysql-profile", Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        string path = Path.Combine(directory, "profile.json");
        const string secret = "sensitive-fixture-profile-value";
        try
        {
            string Profile(string schema, string connection = Connection, Guid? instance = null) =>
                JsonSerializer.Serialize(new { database = schema, serverUuid = instance ?? Instance, connectionString = connection });
            await File.WriteAllTextAsync(path, Profile("s9a1_test_fixture"));
            var valid = await MySqlTestDatabase.ReadProfileAsync(path);
            Check.Equal(Connection, valid.Configuration);
            Check.Equal("s9a1_test_fixture", valid.Schema);
            Check.Equal(Instance, valid.Instance);
            foreach (string input in new[]
            {
                Profile("production"), Profile("s9a1_test_"), Profile("s9a1_test_../production"),
                Profile("s9a1_test_" + new string('a', 55)),
                Profile("s9a1_test_fixture", Connection.Replace("s9a1_test_fixture", "production")),
                Profile("s9a1_test_fixture", instance: Guid.Empty),
                Profile("s9a1_test_fixture", Connection.Replace("127.0.0.1", "production.example")),
                "{\"database\":\"s9a1_test_fixture\",\"" + secret + "\":!}",
                "{\"database\":5,\"connectionString\":\"" + secret + "\"}",
                "[]"
            })
            {
                await File.WriteAllTextAsync(path, input);
                try
                {
                    _ = await MySqlTestDatabase.ReadProfileAsync(path);
                    throw new Exception("A malformed or production test profile was accepted.");
                }
                catch (InvalidOperationException error)
                {
                    Check.True(!error.ToString().Contains(secret, StringComparison.Ordinal));
                    Check.True(!error.ToString().Contains("sample-secret", StringComparison.Ordinal));
                    Check.True(error.InnerException is null);
                }
            }
        }
        finally { Directory.Delete(directory, recursive: true); }
    }

    private static readonly Guid Instance = Guid.Parse("385c98d0-b004-487d-908b-45ea8e8b9ff1");
    private const string Connection = "Server=127.0.0.1;Port=13316;Database=s9a1_test_fixture;User ID=fixture;Password=sample-secret";

    private static Task Configuration()
    {
        var factory = new MySqlConnectionFactory(Connection, "s9a1_test_fixture", Instance);
        Check.Equal("s9a1_test_fixture", factory.Database);
        Check.Equal(Instance, factory.ServerUuid);
        foreach (string server in new[] { "localhost", "127.0.0.1", "::1", "172.18.0.2", "192.168.5.67", "10.0.0.9" })
        {
            var accepted = new MySqlConnectionFactory(Connection.Replace("127.0.0.1", server), "s9a1_test_fixture", Instance);
            Check.Equal("s9a1_test_fixture", accepted.Database);
        }
        foreach (var invalid in new[]
        {
            (Connection, "other_schema", Instance),
            (Connection, "s9a1_test_fixture", Guid.Empty),
            (Connection.Replace("127.0.0.1", "host.example"), "s9a1_test_fixture", Instance),
            (Connection.Replace("127.0.0.1", "127.0.0.1,::1"), "s9a1_test_fixture", Instance),
            (Connection.Replace("Port=13316;", ""), "s9a1_test_fixture", Instance),
            (Connection + ";Server Redirection Mode=Required", "s9a1_test_fixture", Instance),
            (Connection + ";SslMode=999", "s9a1_test_fixture", Instance),
            (Connection + ";SslMode=None", "s9a1_test_fixture", Instance),
            (Connection + ";TlsCipherSuites=sample-secret", "s9a1_test_fixture", Instance),
            (Connection + ";No Backslash Escapes=true", "s9a1_test_fixture", Instance),
            (Connection + ";Allow User Variables=true", "s9a1_test_fixture", Instance),
            (Connection + ";unexpected=sample-secret", "s9a1_test_fixture", Instance)
        })
        {
            try
            {
                _ = new MySqlConnectionFactory(invalid.Item1, invalid.Item2, invalid.Item3);
                throw new InvalidOperationException("Invalid configuration was accepted");
            }
            catch (ArgumentException error)
            {
                Check.True(!error.ToString().Contains("sample-secret", StringComparison.Ordinal));
            }
        }
        return Task.CompletedTask;
    }

    private static Task Version()
    {
        Check.True(MySqlConnectionFactory.SupportsVersion("8.4.13", "MySQL Community Server - GPL"));
        Check.True(MySqlConnectionFactory.SupportsVersion("8.4.13-log", "MySQL Community Server - GPL"));
        Check.True(!MySqlConnectionFactory.SupportsVersion("8.0.12", "MySQL Community Server - GPL"));
        Check.True(!MySqlConnectionFactory.SupportsVersion("8.4.13-MariaDB", "MariaDB Server"));
        Check.True(!MySqlConnectionFactory.SupportsVersion("8.4.13", "Other database server"));
        Check.True(!MySqlConnectionFactory.SupportsVersion("9.7.0", "MySQL Community Server - GPL"));
        return Task.CompletedTask;
    }
}
