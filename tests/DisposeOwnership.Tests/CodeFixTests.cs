using DisposeOwnership.CodeFixes;

namespace DisposeOwnership.Tests;

public class CodeFixTests
{
    [Fact]
    public async Task WrapInUsing_AddsUsingDeclaration()
    {
        await Verify.CodeFixAsync<WrapInUsingCodeFixProvider>(
            """
            using System.IO;
            class C
            {
                void M()
                {
                    var s = {|DOA001:new MemoryStream()|};
                    s.WriteByte(1);
                }
            }
            """,
            """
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
    public async Task AddOwns_AnnotatesParameterAndAddsUsing()
    {
        await Verify.CodeFixAsync<AddOwnsAttributeCodeFixProvider>(
            """
            using System.IO;
            class C
            {
                void M(Stream s)
                {
                    {|DOA004:s.Dispose()|};
                }
            }
            """,
            """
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
    public async Task ImplementIDisposable_DisposesOwnedFields()
    {
        await Verify.CodeFixAsync<ImplementDisposableCodeFixProvider>(
            """
            using System.IO;
            class Holder
            {
                private readonly Stream {|DOA002:_stream = new MemoryStream()|};
            }
            """,
            """
            using System.IO;
            class Holder : System.IDisposable
            {
                private readonly Stream _stream = new MemoryStream();

                public void Dispose()
                {
                    _stream?.Dispose();
                }
            }
            """);
    }

    [Fact]
    public async Task ImplementIAsyncDisposable_AwaitsAsyncFields()
    {
        await Verify.CodeFixAsync<ImplementDisposableCodeFixProvider>(
            """
            using System.IO;
            class Holder
            {
                private readonly Stream {|DOA002:_stream = new MemoryStream()|};
            }
            """,
            """
            using System.IO;
            class Holder : System.IAsyncDisposable
            {
                private readonly Stream _stream = new MemoryStream();

                public async System.Threading.Tasks.ValueTask DisposeAsync()
                {
                    if (_stream is not null) { await _stream.DisposeAsync().ConfigureAwait(false); }
                }
            }
            """,
            codeActionIndex: 1);
    }
}
