namespace DisposeOwnership.Tests;

public class FieldTests
{
    [Fact]
    public async Task FieldInitializerInNonDisposableType_ReportsDoa002()
    {
        await Verify.AnalyzerAsync("""
            using System.IO;
            class Holder
            {
                private readonly Stream {|DOA002:_stream = new MemoryStream()|};
            }
            """);
    }

    [Fact]
    public async Task ConstructorStoresCreation_ReportsDoa002()
    {
        await Verify.AnalyzerAsync("""
            using System.IO;
            class Holder
            {
                private readonly Stream _stream;

                public Holder()
                {
                    {|DOA002:_stream = new MemoryStream()|};
                }
            }
            """);
    }

    [Fact]
    public async Task DisposableHolder_NoDiagnostic()
    {
        await Verify.AnalyzerAsync("""
            using System;
            using System.IO;
            class Holder : IDisposable
            {
                private readonly Stream _stream = new MemoryStream();

                public void Dispose() => _stream.Dispose();
            }
            """);
    }

    [Fact]
    public async Task BorrowsField_NoDiagnostic()
    {
        await Verify.AnalyzerAsync("""
            using System.IO;
            using DisposeOwnership;
            class Holder
            {
                [Borrows]
                private readonly Stream _stream = new MemoryStream();
            }
            """);
    }

    [Fact]
    public async Task FieldAssignedFromParameter_NoDiagnostic()
    {
        await Verify.AnalyzerAsync("""
            using System.IO;
            class Holder
            {
                private readonly Stream _stream;

                public Holder(Stream stream)
                {
                    _stream = stream;
                }
            }
            """);
    }

    [Fact]
    public async Task OwnedLocalStoredInField_ReportsDoa002AndNoLeak()
    {
        await Verify.AnalyzerAsync("""
            using System.IO;
            class Holder
            {
                private Stream? _stream;

                public void Open()
                {
                    var s = new MemoryStream();
                    {|DOA002:_stream = s|};
                }
            }
            """);
    }
}
