namespace DisposeOwnership.Tests;

public class DoubleDisposeTests
{
    [Fact]
    public async Task DisposeTwiceInSequence_ReportsDoa003()
    {
        await Verify.AnalyzerAsync("""
            using System.IO;
            class C
            {
                void M()
                {
                    var s = new MemoryStream();
                    s.Dispose();
                    {|DOA003:s.Dispose()|};
                }
            }
            """);
    }

    [Fact]
    public async Task DisposeInBranchThenAfter_NoDoa003()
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
                        s.Dispose();
                        return;
                    }

                    s.Dispose();
                }
            }
            """);
    }

    [Fact]
    public async Task ExplicitDisposeInsideUsing_NotReportedTwice()
    {
        await Verify.AnalyzerAsync("""
            using System.IO;
            class C
            {
                void M()
                {
                    using var s = new MemoryStream();
                    s.Dispose();
                }
            }
            """);
    }

    [Fact]
    public async Task DisposeAfterReassignment_NoDoa003()
    {
        await Verify.AnalyzerAsync("""
            using System.IO;
            class C
            {
                void M()
                {
                    var s = new MemoryStream();
                    s.Dispose();
                    s = new MemoryStream();
                    s.Dispose();
                }
            }
            """);
    }

    [Fact]
    public async Task DisposeAsyncTwice_ReportsDoa003()
    {
        await Verify.AnalyzerAsync("""
            using System.IO;
            using System.Threading.Tasks;
            class C
            {
                async Task M()
                {
                    var s = new MemoryStream();
                    await s.DisposeAsync();
                    await {|DOA003:s.DisposeAsync()|};
                }
            }
            """);
    }
}
