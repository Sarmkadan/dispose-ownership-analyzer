using DisposeOwnership.Analyzers;

namespace DisposeOwnership.Tests;

public class CatalogTests
{
    [Fact]
    public async Task StreamReaderTakesOwnershipByDefault()
    {
        await Verify.AnalyzerAsync("""
            using System.IO;
            class C
            {
                string M()
                {
                    var s = new MemoryStream();
                    using var reader = new StreamReader(s);
                    return reader.ReadToEnd();
                }
            }
            """);
    }

    [Fact]
    public async Task StreamReaderLeaveOpen_KeepsOwnershipWithCaller()
    {
        await Verify.AnalyzerAsync("""
            using System.IO;
            using System.Text;
            class C
            {
                string M()
                {
                    var s = {|DOA001:new MemoryStream()|};
                    using var reader = new StreamReader(s, Encoding.UTF8, true, 1024, leaveOpen: true);
                    return reader.ReadToEnd();
                }
            }
            """);
    }

    [Fact]
    public async Task HttpClientDisposeHandlerFalse_KeepsHandlerWithCaller()
    {
        await Verify.AnalyzerAsync("""
            using System.Net.Http;
            class C
            {
                void M()
                {
                    var handler = {|DOA001:new HttpClientHandler()|};
                    using var client = new HttpClient(handler, disposeHandler: false);
                }
            }
            """);
    }

    [Fact]
    public async Task HttpClientWithHandler_TransfersHandler()
    {
        await Verify.AnalyzerAsync("""
            using System.Net.Http;
            class C
            {
                void M()
                {
                    var handler = new HttpClientHandler();
                    using var client = new HttpClient(handler);
                }
            }
            """);
    }

    [Fact]
    public async Task AwaitedHttpResponse_MustBeDisposed()
    {
        await Verify.AnalyzerAsync("""
            using System.Net.Http;
            using System.Threading.Tasks;
            class C
            {
                async Task<int> M(HttpClient client)
                {
                    var response = {|DOA001:await client.GetAsync("http://localhost/")|};
                    return (int)response.StatusCode;
                }
            }
            """);
    }

    [Fact]
    public async Task FileOpenReadDiscarded_ReportsDoa001()
    {
        await Verify.AnalyzerAsync("""
            using System.IO;
            class C
            {
                int M(string path) => {|DOA001:File.OpenRead(path)|}.ReadByte();
            }
            """);
    }

    [Fact]
    public async Task AdditionalFileCatalog_AddsTransferRule()
    {
        const string catalog = """
            { "transfers": [ { "type": "Sink", "method": "Accept", "parameter": "stream" } ] }
            """;
        await Verify.AnalyzerAsync(
            """
            using System.IO;
            static class Sink
            {
                public static void Accept(Stream stream) { }
            }

            class C
            {
                void M()
                {
                    var s = new MemoryStream();
                    Sink.Accept(s);
                }
            }
            """,
            ("/0/team.ownership.json", catalog));
    }

    [Fact]
    public void BuiltInCatalog_LoadsEmbeddedRules()
    {
        Assert.True(OwnershipCatalog.BuiltIn.TransferRuleCount >= 10);
    }

    [Fact]
    public void Parse_MissingRequiredField_Throws()
    {
        var error = Assert.Throws<FormatException>(() => OwnershipCatalog.Parse("""{ "transfers": [ { "type": "X", "method": ".ctor" } ] }"""));
        Assert.Contains("parameter", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Parse_NonObjectRoot_Throws()
    {
        Assert.Throws<FormatException>(() => OwnershipCatalog.Parse("[1, 2]"));
    }

    [Fact]
    public void MiniJson_ParsesNestedValuesAndEscapes()
    {
        var value = MiniJson.Parse("""{ "a": [1, 2.5, true, null], "b": "x\"yA" }""");
        var obj = Assert.IsType<Dictionary<string, object?>>(value);
        var list = Assert.IsType<List<object?>>(obj["a"]);
        Assert.Equal(new object?[] { 1d, 2.5d, true, null }, list);
        Assert.Equal("x\"yA", obj["b"]);
    }

    [Fact]
    public void MiniJson_TrailingGarbage_Throws()
    {
        Assert.Throws<FormatException>(() => MiniJson.Parse("{} x"));
    }
}
