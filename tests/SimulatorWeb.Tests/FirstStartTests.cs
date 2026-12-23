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
            using var login = await http.PostAsJsonAsync("/api/auth/login", new { username = "engineer", password = "1234" });
            using var change = await http.PostAsJsonAsync("/api/auth/change-password", new { currentPassword = "1234", newPassword = "test-password" });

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
