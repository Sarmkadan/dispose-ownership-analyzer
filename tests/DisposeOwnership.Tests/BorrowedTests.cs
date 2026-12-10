namespace DisposeOwnership.Tests;

public class BorrowedTests
{
    [Fact]
    public async Task DisposingParameter_ReportsDoa004()
    {
        await Verify.AnalyzerAsync("""
            using System.IO;
            class C
            {
                void M(Stream s)
                {
                    s.WriteByte(1);
                    {|DOA004:s.Dispose()|};
                }
            }
            """);
    }

    [Fact]
    public async Task DisposingOwnsParameter_NoDiagnostic()
    {
        await Verify.AnalyzerAsync("""
            using System.IO;
            using DisposeOwnership;
            class C
            {
                void M([Owns] Stream s)
                {
                    s.Dispose();
                }
            }
            """);
    }

    [Fact]
    public async Task DisposingAliasOfParameter_ReportsDoa004()
    {
        await Verify.AnalyzerAsync("""
            using System.IO;
            class C
            {
                void M(Stream input)
                {
                    var s = input;
                    {|DOA004:s.Dispose()|};
                }
            }
            """);
    }

    [Fact]
    public async Task UsingOnParameter_IsNotReported()
    {
        await Verify.AnalyzerAsync("""
            using System.IO;
            class C
            {
                void M(Stream s)
                {
                    s.Flush();
                }
            }
            """);
    }

    [Fact]
    public async Task BorrowsMethodResult_IsNotOwned()
    {
        await Verify.AnalyzerAsync("""
            using System;
            using System.IO;
            using DisposeOwnership;
            class Pool : IDisposable
            {
                private readonly MemoryStream _shared = new MemoryStream();

                [Borrows]
                public Stream Rent() => _shared;

                public void Dispose() => _shared.Dispose();
            }

            class C
            {
                void M(Pool pool)
                {
                    var s = pool.Rent();
                    s.WriteByte(1);
                }
            }
            """);
    }
}
