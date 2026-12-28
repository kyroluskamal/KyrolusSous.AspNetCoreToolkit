using System.Collections;
using KyrolusSous.ExceptionHandling.Abstractions.Models;
using KyrolusSous.ExceptionHandling.Runtime;
using KyrolusSous.ExceptionHandling.Runtime.Helpers;
using KyrolusSous.ExceptionHandling.Runtime.Mapping;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Options;

namespace KyrolusSous.ExceptionHandling.Runtime.UnitTests;

public class ExceptionHandlingSecurityAuditRegressionTests
{
    [Fact(DisplayName = "Security: Default metadata sanitizer scrubs nested typed dicts, Hashtable, and lists")]
    public void Sanitizer_ScrubsNestedTypedDictionariesAndCollections()
    {
        var sanitizer = new KyrolusDefaultErrorMetadataSanitizer(Options.Create(new KyrolusExceptionHandlingOptions()));
        var input = new Dictionary<string, object?>
        {
            ["typed"] = new Dictionary<string, string> { ["api_key"] = "secret-1", ["ok"] = "v1" },
            ["nonGeneric"] = new Hashtable { ["passphrase"] = "secret-2", ["safe"] = "v2" },
            ["list"] = new object[] { new Dictionary<string, string> { ["connection-string"] = "secret-3", ["env"] = "prod" } },
            ["credential"] = "secret-4"
        };

        var result = sanitizer.Sanitize(input, new KyrolusErrorContext(null, null, null, null, null, null, null));

        result.ShouldNotContainKey("credential");
        var typed = result["typed"].ShouldBeOfType<Dictionary<string, string>>();
        typed.ShouldNotContainKey("api_key");
        typed["ok"].ShouldBe("v1");

        var nonGeneric = result["nonGeneric"].ShouldBeOfType<Dictionary<string, object?>>();
        nonGeneric.ShouldNotContainKey("passphrase");
        nonGeneric["safe"].ShouldBe("v2");

        var list = result["list"].ShouldBeOfType<List<object?>>();
        var first = list[0].ShouldBeOfType<Dictionary<string, string>>();
        first.ShouldNotContainKey("connection-string");
        first["env"].ShouldBe("prod");
    }

    [Fact(DisplayName = "Security: FrameworkExceptionMapper hides raw exception.Message by default")]
    public void FrameworkMapper_HidesRawMessageByDefault()
    {
        var mapper = new KyrolusFrameworkExceptionMapper();
        var ex = new HttpRequestException("Connection refused to http://internal-secret-host:8443");
        var ctx = new KyrolusErrorContext("t1", "c1", null, null, "/", "GET", null);

        mapper.TryMap(ex, ctx, out var mapping).ShouldBeTrue();
        mapping.Error.Detail!.ShouldNotContain("internal-secret-host");
        mapping.Error.Detail.ShouldBe("An upstream HTTP service error occurred.");
    }

    [Fact(DisplayName = "Security: HttpErrorContextFactory strips control chars and bounds lengths")]
    public void ContextFactory_SanitizesAndBoundsValues()
    {
        var httpContext = new DefaultHttpContext();
        httpContext.Request.Headers["X-Correlation-ID"] = "abc\r\nforged" + new string('x', 200);
        httpContext.Request.Path = "/api/" + new string('p', 600);
        httpContext.Request.Method = "GET";

        var factory = new KyrolusHttpErrorContextFactory(Options.Create(new KyrolusExceptionHandlingOptions()));
        var errorContext = factory.Create(httpContext);

        errorContext.CorrelationId!.ShouldNotContain("\r");
        errorContext.CorrelationId!.ShouldNotContain("\n");
        errorContext.CorrelationId!.Length.ShouldBe(128);
        errorContext.Path!.Length.ShouldBe(512);
    }

    [Fact(DisplayName = "Security: RedactSensitiveText scrubs bearer tokens and credential pairs")]
    public void RedactSensitiveText_ScrubsSecrets()
    {
        var raw = "Auth failed: Bearer eyJhbGciOiJIUzI1NiJ9.abc.def password=MySuperSecretPassword; api_key:sk_live_123";
        var redacted = KyrolusExceptionEnrichmentHelper.RedactSensitiveText(raw)!;

        redacted.ShouldNotContain("eyJhbGciOiJIUzI1NiJ9");
        redacted.ShouldNotContain("MySuperSecretPassword");
        redacted.ShouldNotContain("sk_live_123");
        redacted.ShouldContain("[REDACTED]");
    }
}
