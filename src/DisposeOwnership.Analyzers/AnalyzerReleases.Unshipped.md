; Unshipped analyzer release
; https://github.com/dotnet/roslyn-analyzers/blob/main/src/Microsoft.CodeAnalysis.Analyzers/ReleaseTrackingAnalyzers.Help.md

### New Rules

Rule ID | Category | Severity | Notes
--------|----------|----------|-------
DOA001 | Reliability | Warning | Disposable created and never disposed or transferred
DOA002 | Reliability | Warning | Disposable stored in a field of a non-disposable type
DOA003 | Reliability | Warning | Disposable disposed twice along a single path
DOA004 | Reliability | Warning | Borrowed disposable is disposed
