namespace DisposeOwnership.Tests;

public class LeakTests
{
    [Fact]
    public async Task LocalNeverDisposed_ReportsDoa001()
    {
        await Verify.AnalyzerAsync("""
            using System.IO;
            class C
            {
                void M()
                {
                    var s = {|DOA001:new MemoryStream()|};
                    s.WriteByte(1);
                }
            }
            """);
    }

    [Fact]
    public async Task UsingDeclaration_NoDiagnostic()
    {
        await Verify.AnalyzerAsync("""
            using System.IO;
            class C
            {
                void M()
                {
                    using var s = new MemoryStream();
                    s.WriteByte(1);
                }
            }
            """);
    }

    [Fact]
    public async Task UsingStatement_NoDiagnostic()
    {
        await Verify.AnalyzerAsync("""
            using System.IO;
            class C
            {
                void M()
                {
                    using (var s = new MemoryStream())
                    {
                        s.WriteByte(1);
                    }
                }
            }
            """);
    }

    [Fact]
    public async Task ExplicitDispose_NoDiagnostic()
    {
        await Verify.AnalyzerAsync("""
            using System.IO;
            class C
            {
                void M()
                {
                    var s = new MemoryStream();
                    s.WriteByte(1);
                    s.Dispose();
                }
            }
            """);
    }

    [Fact]
    public async Task DisposedOnlyInOneBranch_ReportsDoa001()
    {
        await Verify.AnalyzerAsync("""
            using System.IO;
            class C
            {
                void M(bool flag)
                {
                    var s = {|DOA001:new MemoryStream()|};
                    if (flag)
                    {
                        s.Dispose();
                    }
                }
            }
            """);
    }

    [Fact]
    public async Task DisposedInBothBranches_NoDiagnostic()
    {
        await Verify.AnalyzerAsync("""
            using System.IO;
            class C
            {
                void M(bool flag)
                {
                    var s = new MemoryStream();
                    if (flag)
                    {
                        s.WriteByte(1);
                        s.Dispose();
                    }
                    else
                    {
                        s.Dispose();
                    }
                }
            }
            """);
    }

    [Fact]
    public async Task TryFinallyDispose_NoDiagnostic()
    {
        await Verify.AnalyzerAsync("""
            using System.IO;
            class C
            {
                void M()
                {
                    var s = new MemoryStream();
                    try
                    {
                        s.WriteByte(1);
                    }
                    finally
                    {
                        s.Dispose();
                    }
                }
            }
            """);
    }

    [Fact]
    public async Task ConditionalAccessDispose_NoDiagnostic()
    {
        await Verify.AnalyzerAsync("""
            using System.IO;
            class C
            {
                void M()
                {
                    var s = new MemoryStream();
                    s.WriteByte(1);
                    s?.Dispose();
                }
            }
            """);
    }

    [Fact]
    public async Task ReturnedLocal_IsTransferred()
    {
        await Verify.AnalyzerAsync("""
            using System.IO;
            class C
            {
                Stream M()
                {
                    var s = new MemoryStream();
                    s.WriteByte(1);
                    return s;
                }
            }
            """);
    }

    [Fact]
    public async Task DiscardedCreation_ReportsDoa001()
    {
        await Verify.AnalyzerAsync("""
            using System.IO;
            class C
            {
                void M()
                {
                    {|DOA001:new MemoryStream()|};
                }
            }
            """);
    }

    [Fact]
    public async Task CreationPassedToBorrowingParameter_ReportsDoa001()
    {
        await Verify.AnalyzerAsync("""
            using System.IO;
            class C
            {
                static void Consume(Stream s) => s.WriteByte(1);

                void M()
                {
                    Consume({|DOA001:new MemoryStream()|});
                }
            }
            """);
    }

    [Fact]
    public async Task LocalPassedToOwnsParameter_IsTransferred()
    {
        await Verify.AnalyzerAsync("""
            using System.IO;
            using DisposeOwnership;
            class C
            {
                static void Consume([Owns] Stream s) => s.Dispose();

                void M()
                {
                    var s = new MemoryStream();
                    Consume(s);
                }
            }
            """);
    }

    [Fact]
    public async Task OverwrittenOwnedLocal_ReportsFirstCreation()
    {
        await Verify.AnalyzerAsync("""
            using System.IO;
            class C
            {
                void M()
                {
                    var s = {|DOA001:new MemoryStream()|};
                    s = new MemoryStream();
                    s.Dispose();
                }
            }
            """);
    }

    [Fact]
    public async Task AliasDisposed_NoDiagnostic()
    {
        await Verify.AnalyzerAsync("""
            using System.IO;
            class C
            {
                void M()
                {
                    var a = new MemoryStream();
                    var b = a;
                    b.Dispose();
                }
            }
            """);
    }

    [Fact]
    public async Task AddedToCollection_IsTransferred()
    {
        await Verify.AnalyzerAsync("""
            using System.Collections.Generic;
            using System.IO;
            class C
            {
                void M(List<Stream> streams)
                {
                    var s = new MemoryStream();
                    streams.Add(s);
                    streams.Add(new MemoryStream());
                }
            }
            """);
    }

    [Fact]
    public async Task CapturedByLambda_IsNotTracked()
    {
        await Verify.AnalyzerAsync("""
            using System;
            using System.IO;
            class C
            {
                Action M()
                {
                    var s = new MemoryStream();
                    return () => s.Dispose();
                }
            }
            """);
    }

    [Fact]
    public async Task ThrowPath_IsNotReported()
    {
        await Verify.AnalyzerAsync("""
            using System;
            using System.IO;
            class C
            {
                void M(bool bad)
                {
                    var s = new MemoryStream();
                    if (bad)
                    {
                        throw new InvalidOperationException();
                    }

                    s.Dispose();
                }
            }
            """);
    }

    [Fact]
    public async Task LoopWithDisposeEachIteration_NoDiagnostic()
    {
        await Verify.AnalyzerAsync("""
            using System.IO;
            class C
            {
                void M(int n)
                {
                    for (var i = 0; i < n; i++)
                    {
                        var s = new MemoryStream();
                        s.WriteByte((byte)i);
                        s.Dispose();
                    }
                }
            }
            """);
    }

    [Fact]
    public async Task OwnsFactoryResultDiscarded_ReportsDoa001()
    {
        await Verify.AnalyzerAsync("""
            using System.IO;
            using DisposeOwnership;
            class C
            {
                [return: Owns]
                static Stream Open() => new MemoryStream();

                void M()
                {
                    {|DOA001:Open()|}.WriteByte(1);
                }
            }
            """);
    }

    [Fact]
    public async Task TaskResults_AreIgnored()
    {
        await Verify.AnalyzerAsync("""
            using System.Threading.Tasks;
            class C
            {
                void M()
                {
                    var t = Task.Run(() => 1);
                    t.Wait();
                }
            }
            """);
    }
}
