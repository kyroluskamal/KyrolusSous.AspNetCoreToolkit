using System.Text.Json;
using KyrolusSous.EndpointKit.Core.Streaming;
using Microsoft.AspNetCore.Http;
using Shouldly;

namespace KyrolusSous.EndpointKit.UnitTests;

public sealed class KyrolusNdjsonResultTests
{
    private sealed record StreamEvent(int Id, string EventName);

    private static async IAsyncEnumerable<StreamEvent> GenerateEventsAsync()
    {
        yield return new StreamEvent(1, "Created");
        await Task.Yield();
        yield return new StreamEvent(2, "Updated");
    }

    [Fact(DisplayName = "KyrolusNdjsonResult: Streams newline-delimited JSON using .NET 11 SerializeAsyncEnumerable and PascalCase policy")]
    public async Task ExecuteAsync_WritesNdjsonWithPascalCase()
    {
        var context = new DefaultHttpContext();
        using var body = new MemoryStream();
        context.Response.Body = body;

        var options = new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.PascalCase
        };

        var result = new KyrolusNdjsonResult<StreamEvent>(GenerateEventsAsync(), options);
        await result.ExecuteAsync(context);

        context.Response.ContentType.ShouldBe("application/x-ndjson; charset=utf-8");

        body.Position = 0;
        var text = await new StreamReader(body).ReadToEndAsync();
        var lines = text.Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);

        lines.Length.ShouldBe(2);
        lines[0].ShouldContain("\"Id\":1");
        lines[0].ShouldContain("\"EventName\":\"Created\"");
        lines[1].ShouldContain("\"Id\":2");
        lines[1].ShouldContain("\"EventName\":\"Updated\"");
    }
}
