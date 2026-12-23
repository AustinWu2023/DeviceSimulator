using System.Net.Http.Json;
using System.Text.Json;

namespace SimulatorWeb.Tests;

public class FirstStartTests
{
    [Fact]
    public async Task An_empty_database_is_prepared_before_devices_are_loaded()
    {
        var connectionString = TestDatabase.CreateEmpty();
        var directory = Directory.CreateTempSubdirectory("simulator-web-tests-").FullName;
        try
        {
            using var app = new TestApp(connectionString, directory, new ManualTime(DateTimeOffset.UtcNow)) { SeedDemoData = true };
            using var http = app.CreateClient();

            foreach (var url in new[] { "/api/devices", "/api/power-analyzers", "/api/plcs" })
            {
                var items = await http.GetFromJsonAsync<JsonElement>(url);
                Assert.Equal(2, items.GetArrayLength());
                Assert.All(items.EnumerateArray(), d => Assert.False(d.GetProperty("publishEnabled").GetBoolean()));
            }
        }
        finally
        {
            TestDatabase.Drop(connectionString);
            Directory.Delete(directory, recursive: true);
        }
    }
}
