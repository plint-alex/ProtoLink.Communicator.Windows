using System.Net;
using System.Text;
using System.Text.Json;

namespace ProtoLink.Communicator.Windows.IntegrationTests;

/// <summary>Offline fake for POST AddEntities — echo TempIds in request order.</summary>
internal static class OfflineAddEntitiesStub
{
    public static bool IsAddEntitiesPath(string path) =>
        path.Contains("AddEntities", StringComparison.OrdinalIgnoreCase);

    public static HttpResponseMessage Respond(string body)
    {
        var ids = EchoTempIds(body);
        var json = "{\"ids\":[" + string.Join(",", ids.Select(id => $"\"{id}\"")) + "]}";
        return new HttpResponseMessage(HttpStatusCode.OK)
        {
            Content = new StringContent(json, Encoding.UTF8, "application/json")
        };
    }

    public static List<Guid> EchoTempIds(string body)
    {
        var ids = new List<Guid>();
        using var doc = JsonDocument.Parse(string.IsNullOrWhiteSpace(body) ? "{}" : body);
        if (doc.RootElement.TryGetProperty("items", out var items)
            && items.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in items.EnumerateArray())
            {
                if (item.TryGetProperty("tempId", out var t) && t.TryGetGuid(out var g))
                    ids.Add(g);
                else if (item.TryGetProperty("TempId", out var t2) && t2.TryGetGuid(out var g2))
                    ids.Add(g2);
                else
                    ids.Add(Guid.NewGuid());
            }
        }

        if (ids.Count == 0)
            ids.Add(Guid.NewGuid());
        return ids;
    }
}
