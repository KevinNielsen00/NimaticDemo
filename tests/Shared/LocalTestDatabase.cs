using Npgsql;
using System.Xml.Linq;
using Microsoft.AspNetCore.DataProtection.Repositories;

// Test infrastructure only. Never consume the application's connection string.
internal sealed class LocalTestDatabase : IAsyncDisposable
{
    private readonly string _controlConnection;
    public string Name { get; }
    public string ConnectionString { get; }

    private LocalTestDatabase(string controlConnection, string name, string connectionString)
    {
        _controlConnection = controlConnection;
        Name = name;
        ConnectionString = connectionString;
    }

    public static async Task<LocalTestDatabase> CreateAsync()
    {
        var password = Environment.GetEnvironmentVariable("NIMATIC_TEST_DB_PASSWORD");
        if (string.IsNullOrWhiteSpace(password))
            throw new InvalidOperationException("Set NIMATIC_TEST_DB_PASSWORD for the dedicated local test PostgreSQL server.");

        var config = new NpgsqlConnectionStringBuilder
        {
            Host = "127.0.0.1",
            Port = 55432,
            Database = "nimatic_mqtt_test",
            Username = "nimatic_test",
            Password = password,
            Timeout = 5,
            CommandTimeout = 30,
            Pooling = false,
            SslMode = SslMode.Disable
        };
        var controlConnection = config.ConnectionString;
        await using var control = new NpgsqlConnection(controlConnection);
        await control.OpenAsync();
        await using (var probe = new NpgsqlCommand("SELECT current_database(), current_user", control))
        await using (var reader = await probe.ExecuteReaderAsync())
        {
            if (!await reader.ReadAsync() || reader.GetString(0) != "nimatic_mqtt_test" ||
                reader.GetString(1) != "nimatic_test")
                throw new InvalidOperationException("Unexpected control database or user; no test database created.");
        }

        // The identifier is generated here, never supplied by configuration or a user.
        var name = "nimatic_check_" + Guid.NewGuid().ToString("N");
        await using (var create = new NpgsqlCommand($"CREATE DATABASE \"{name}\"", control))
            await create.ExecuteNonQueryAsync();
        config.Database = name;
        Console.WriteLine($"Created isolated database: {name}");
        return new LocalTestDatabase(controlConnection, name, config.ConnectionString);
    }

    public async ValueTask DisposeAsync()
    {
        // Only remove the unique database created by this instance.
        await using var control = new NpgsqlConnection(_controlConnection);
        await control.OpenAsync();
        await using var command = new NpgsqlCommand($"DROP DATABASE \"{Name}\"", control);
        await command.ExecuteNonQueryAsync();
        Console.WriteLine($"Removed isolated database: {Name}");
    }
}

// Prevent the temporary HTTP hosts from reading or writing user data-protection keys.
internal sealed class TestXmlRepository : IXmlRepository
{
    private readonly List<XElement> _elements = [];

    public IReadOnlyCollection<XElement> GetAllElements()
    {
        lock (_elements)
            return _elements.Select(element => new XElement(element)).ToArray();
    }

    public void StoreElement(XElement element, string friendlyName)
    {
        lock (_elements)
            _elements.Add(new XElement(element));
    }
}
