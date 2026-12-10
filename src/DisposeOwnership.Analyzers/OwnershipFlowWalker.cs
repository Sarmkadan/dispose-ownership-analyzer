using System.Collections.Immutable;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.FlowAnalysis;
using Microsoft.CodeAnalysis.Operations;

namespace DisposeOwnership.Analyzers;

/// <summary>
/// Intra-procedural forward dataflow over a <see cref="ControlFlowGraph"/> that tracks who owns each
/// disposable local. The analysis first iterates to a fixpoint silently, then replays every block once
/// with reporting enabled so that diagnostics are based on the final, stable states.
/// </summary>
/// <remarks>
/// Finally regions are replayed linearly on every edge that leaves the protected region. Catch handlers
/// start from the join of all states seen inside the try block. Paths ending in <c>throw</c> are not
/// checked for leaks.
/// </remarks>
internal sealed class OwnershipFlowWalker
{
    private const int MaxPasses = 64;

    private readonly ControlFlowGraph _cfg;
    private readonly KnownSymbols _symbols;
    private readonly OwnershipCatalog _catalog;
    private readonly ImmutableHashSet<ILocalSymbol> _escapedLocals;
    private readonly Action<Diagnostic> _report;
    private readonly Dictionary<(int Source, bool Conditional), OwnershipState> _edges = [];
    private readonly Dictionary<CaptureId, FlowValue> _captureAliases = [];
    private readonly Dictionary<object, string> _slotNames = [];
    private readonly HashSet<(string Id, Location Location)> _reported = [];
    private readonly OwnershipState?[] _inputs;
    private OwnershipState _state = OwnershipState.Empty;
    private bool _reporting;

    public OwnershipFlowWalker(
        ControlFlowGraph cfg,
        KnownSymbols symbols,
        OwnershipCatalog catalog,
        ImmutableHashSet<ILocalSymbol> escapedLocals,
        Action<Diagnostic> report)
    {
        _cfg = cfg;
        _symbols = symbols;
        _catalog = catalog;
        _escapedLocals = escapedLocals;
        _report = report;
        _inputs = new OwnershipState?[cfg.Blocks.Length];
    }

    /// <summary>
    /// Collects locals referenced from lambdas or local functions; their lifetime escapes this analysis.
    /// </summary>
    public static ImmutableHashSet<ILocalSymbol> FindEscapedLocals(IOperation root)
    {
        var builder = ImmutableHashSet.CreateBuilder<ILocalSymbol>(SymbolEqualityComparer.Default);
        foreach (var op in root.Descendants())
        {
            if (op is IAnonymousFunctionOperation or ILocalFunctionOperation)
            {
                foreach (var reference in op.Descendants().OfType<ILocalReferenceOperation>())
                {
                    builder.Add(reference.Local);
                }
            }
        }

        return builder.ToImmutable();
    }

    public void Run()
    {
        for (var pass = 0; pass < MaxPasses; pass++)
        {
            if (!Pass())
            {
                break;
            }
        }

        _reporting = true;
        foreach (var block in _cfg.Blocks)
        {
            var input = _inputs[block.Ordinal];
            if (input is not null && !IsInFinally(block))
            {
                ProcessBlock(block, input);
            }
        }

        var exit = _cfg.Blocks[_cfg.Blocks.Length - 1];
        var exitState = JoinPredecessors(exit);
        if (exitState is null)
        {
            return;
        }

        foreach (var slot in exitState.Slots)
        {
            foreach (var fact in exitState.Get(slot))
            {
                if (fact.Kind == OwnershipKind.Owned && fact.Origin is not null)
                {
                    Report(OwnershipDescriptors.NotDisposed, fact.Origin, null, fact.Name ?? "value");
                }
            }
        }
    }

    private bool Pass()
    {
        var changed = false;
        foreach (var block in _cfg.Blocks)
        {
            if (IsInFinally(block))
            {
                continue;
            }

            var input = ComputeInput(block);
            if (input is null)
            {
                continue;
            }

            var previous = _inputs[block.Ordinal];
            if (previous is not null && previous.Equals(input))
            {
                continue;
            }

            _inputs[block.Ordinal] = input;
            changed = true;
            ProcessBlock(block, input);
        }

        return changed;
    }

    private OwnershipState? ComputeInput(BasicBlock block)
    {
        if (block.Kind == BasicBlockKind.Entry)
        {
            return OwnershipState.Empty;
        }

        if (!block.Predecessors.IsEmpty)
        {
            return JoinPredecessors(block);
        }

        var tryRegion = FindProtectedTryRegion(block);
        if (tryRegion is null)
        {
            return null;
        }

        OwnershipState? joined = null;
        for (var i = tryRegion.FirstBlockOrdinal; i <= tryRegion.LastBlockOrdinal; i++)
        {
            var state = _inputs[i];
            if (state is not null)
            {
                joined = joined is null ? state : joined.Join(state);
            }
        }

        return joined;
    }

    private OwnershipState? JoinPredecessors(BasicBlock block)
    {
        OwnershipState? joined = null;
        foreach (var branch in block.Predecessors)
        {
            if (_edges.TryGetValue((branch.Source.Ordinal, branch.IsConditionalSuccessor), out var state))
            {
                joined = joined is null ? state : joined.Join(state);
            }
        }

        return joined;
    }

    private static ControlFlowRegion? FindProtectedTryRegion(BasicBlock block)
    {
        for (var region = block.EnclosingRegion; region is not null && region.FirstBlockOrdinal == block.Ordinal; region = region.EnclosingRegion)
        {
            if (region.Kind is ControlFlowRegionKind.Catch or ControlFlowRegionKind.Filter)
            {
                var tryAndCatch = region.EnclosingRegion;
                if (tryAndCatch?.Kind == ControlFlowRegionKind.FilterAndHandler)
                {
                    tryAndCatch = tryAndCatch.EnclosingRegion;
                }

                return tryAndCatch?.NestedRegions.FirstOrDefault(r => r.Kind == ControlFlowRegionKind.Try);
            }
        }

        return null;
    }

    private static bool IsInFinally(BasicBlock block)
    {
        for (var region = block.EnclosingRegion; region is not null; region = region.EnclosingRegion)
        {
            if (region.Kind is ControlFlowRegionKind.Finally)
            {
                return true;
            }
        }

        return false;
    }

    private void ProcessBlock(BasicBlock block, OwnershipState input)
    {
        _state = input;
        ExecuteOperations(block);

        var branchValue = block.BranchValue;
        object? nullCheckedSlot = null;
        var nullWhenTrue = false;
        if (branchValue is not null)
        {
            if (block.ConditionalSuccessor is not null)
            {
                nullCheckedSlot = MatchNullCheck(branchValue, out nullWhenTrue);
                Discard(Eval(branchValue));
            }
            else if (block.FallThroughSuccessor?.Semantics == ControlFlowBranchSemantics.Return)
            {
                Escape(Eval(branchValue));
            }
            else
            {
                Escape(Eval(branchValue));
            }
        }

        var after = _state;
        if (block.FallThroughSuccessor is { } fallThrough)
        {
            // The fall-through edge is taken when the condition does not match ConditionKind.
            var isNull = block.ConditionKind == ControlFlowConditionKind.WhenTrue ? !nullWhenTrue : nullWhenTrue;
            StoreEdge(fallThrough, Refine(after, nullCheckedSlot, isNull));
        }

        if (block.ConditionalSuccessor is { } conditional)
        {
            var isNull = block.ConditionKind == ControlFlowConditionKind.WhenTrue ? nullWhenTrue : !nullWhenTrue;
            StoreEdge(conditional, Refine(after, nullCheckedSlot, isNull));
        }
    }

    private static OwnershipState Refine(OwnershipState state, object? slot, bool isNull) =>
        slot is not null && isNull && state.IsTracked(slot) ? state.Remove(slot) : state;

    private void StoreEdge(ControlFlowBranch branch, OwnershipState state)
    {
        foreach (var region in branch.FinallyRegions)
        {
            state = RunRegionLinearly(region, state);
        }

        _edges[(branch.Source.Ordinal, branch.IsConditionalSuccessor)] = state;
    }

    private OwnershipState RunRegionLinearly(ControlFlowRegion region, OwnershipState state)
    {
        var saved = _state;
        _state = state;
        for (var i = region.FirstBlockOrdinal; i <= region.LastBlockOrdinal; i++)
        {
            var block = _cfg.Blocks[i];
            ExecuteOperations(block);
            if (block.BranchValue is not null)
            {
                Discard(Eval(block.BranchValue));
            }
        }

        var result = _state;
        _state = saved;
        return result;
    }

    private void ExecuteOperations(BasicBlock block)
    {
        foreach (var operation in block.Operations)
        {
            Discard(Eval(operation));
        }
    }

    /// <summary>
    /// Recognizes <c>x == null</c>, <c>x != null</c>, <c>x is null</c> and the lowered <c>?.</c> null test on a tracked slot.
    /// </summary>
    private object? MatchNullCheck(IOperation condition, out bool nullWhenTrue)
    {
        nullWhenTrue = true;
        switch (condition)
        {
            case IIsNullOperation isNull:
                return SlotOf(isNull.Operand);
            case IBinaryOperation { OperatorKind: BinaryOperatorKind.Equals or BinaryOperatorKind.NotEquals } binary:
                nullWhenTrue = binary.OperatorKind == BinaryOperatorKind.Equals;
                if (IsNullLiteral(binary.RightOperand))
                {
                    return SlotOf(binary.LeftOperand);
                }

                return IsNullLiteral(binary.LeftOperand) ? SlotOf(binary.RightOperand) : null;
            case IIsPatternOperation { Pattern: IConstantPatternOperation constant } pattern when IsNullLiteral(constant.Value):
                return SlotOf(pattern.Value);
            case IIsPatternOperation { Pattern: INegatedPatternOperation { Pattern: IConstantPatternOperation constant } } pattern when IsNullLiteral(constant.Value):
                nullWhenTrue = false;
                return SlotOf(pattern.Value);
            case IUnaryOperation { OperatorKind: UnaryOperatorKind.Not } not:
                var inner = MatchNullCheck(not.Operand, out var innerNull);
                nullWhenTrue = !innerNull;
                return inner;
            default:
                return null;
        }
    }

    private static bool IsNullLiteral(IOperation operation) =>
        Unwrap(operation) is { ConstantValue: { HasValue: true, Value: null } };

    private object? SlotOf(IOperation operation)
    {
        var value = Peek(operation);
        return value.Kind == FlowValueKind.Slot ? value.Slot : null;
    }

    private static IOperation Unwrap(IOperation operation)
    {
        while (true)
        {
            switch (operation)
            {
                case IConversionOperation conversion:
                    operation = conversion.Operand;
                    break;
                case IParenthesizedOperation parenthesized:
                    operation = parenthesized.Operand;
                    break;
                default:
                    return operation;
            }
        }
    }

    /// <summary>Evaluates a reference without side effects (used for null checks).</summary>
    private FlowValue Peek(IOperation operation) => Unwrap(operation) switch
    {
        ILocalReferenceOperation local when IsTrackedLocal(local.Local) => FlowValue.ForSlot(local.Local, local.Local.Name),
        IFlowCaptureReferenceOperation capture => ResolveCapture(capture.Id),
        IParameterReferenceOperation parameter when _symbols.IsDisposableType(parameter.Parameter.Type) => FlowValue.ForParameter(parameter.Parameter),
        _ => FlowValue.None,
    };

    private FlowValue Eval(IOperation? operation)
    {
        switch (operation)
        {
            case null:
                return FlowValue.None;
            case IConversionOperation conversion:
                return Eval(conversion.Operand);
            case IParenthesizedOperation parenthesized:
                return Eval(parenthesized.Operand);
            case ILocalReferenceOperation or IFlowCaptureReferenceOperation or IParameterReferenceOperation:
                return Peek(operation);
            case IObjectCreationOperation creation:
                ConsumeArguments(creation.Constructor, creation.Arguments);
                Eval(creation.Initializer);
                return IsTrackedType(creation.Type)
                    ? FlowValue.Fresh(creation.Syntax.GetLocation(), creation.Type!.Name, soft: false)
                    : FlowValue.None;
            case IInvocationOperation invocation:
                return EvalInvocation(invocation);
            case IAwaitOperation await:
                return EvalAwait(await);
            case ISimpleAssignmentOperation assignment:
                EvalAssignment(assignment);
                return FlowValue.None;
            case IFlowCaptureOperation capture:
                EvalCapture(capture);
                return FlowValue.None;
            case IExpressionStatementOperation statement:
                Discard(Eval(statement.Operation));
                return FlowValue.None;
            case IReturnOperation ret:
                Escape(Eval(ret.ReturnedValue));
                return FlowValue.None;
            case IPropertyReferenceOperation property:
                Discard(Eval(property.Instance));
                foreach (var argument in property.Arguments)
                {
                    Eval(argument.Value);
                }

                return FlowValue.None;
            case IFieldReferenceOperation field:
                Discard(Eval(field.Instance));
                return FlowValue.None;
            case IArrayInitializerOperation or ITupleOperation or IAnonymousObjectCreationOperation:
                foreach (var child in operation.ChildOperations)
                {
                    Escape(Eval(child));
                }

                return FlowValue.None;
            case IAnonymousFunctionOperation or IFlowAnonymousFunctionOperation or ILocalFunctionOperation or IDelegateCreationOperation:
                return FlowValue.None;
            default:
                foreach (var child in operation.ChildOperations)
                {
                    Eval(child);
                }

                return FlowValue.None;
        }
    }

    private FlowValue EvalInvocation(IInvocationOperation invocation)
    {
        var method = invocation.TargetMethod;
        if (IsDisposeMethod(method))
        {
            HandleDispose(Eval(invocation.Instance), invocation);
            return FlowValue.None;
        }

        Discard(Eval(invocation.Instance));
        ConsumeArguments(method, invocation.Arguments);

        if (!IsTrackedType(method.ReturnType) || _symbols.ReturnHasBorrows(method) || _catalog.IsBorrowedReturn(method))
        {
            return FlowValue.None;
        }

        var hard = _symbols.ReturnHasOwns(method) || _catalog.IsOwnedFactory(method);
        return FlowValue.Fresh(invocation.Syntax.GetLocation(), method.ReturnType.Name, soft: !hard);
    }

    private FlowValue EvalAwait(IAwaitOperation await)
    {
        Eval(await.Operation);
        if (!IsTrackedType(await.Type))
        {
            return FlowValue.None;
        }

        if (Unwrap(await.Operation) is IInvocationOperation invocation)
        {
            var method = invocation.TargetMethod;
            if (_symbols.ReturnHasBorrows(method) || _catalog.IsBorrowedReturn(method))
            {
                return FlowValue.None;
            }

            var hard = _symbols.ReturnHasOwns(method) || _catalog.IsAsyncFactory(method);
            return FlowValue.Fresh(await.Syntax.GetLocation(), await.Type!.Name, soft: !hard);
        }

        return FlowValue.Fresh(await.Syntax.GetLocation(), await.Type!.Name, soft: true);
    }

    private void EvalAssignment(ISimpleAssignmentOperation assignment)
    {
        var value = Eval(assignment.Value);
        switch (Unwrap(assignment.Target))
        {
            case ILocalReferenceOperation local when IsTrackedLocal(local.Local):
                Assign(local.Local, local.Local.Name, value);
                break;
            case IFieldReferenceOperation field:
                Discard(Eval(field.Instance));
                CheckFieldStore(field.Field, value, assignment.Syntax.GetLocation());
                Escape(value);
                break;
            case IDiscardOperation:
                Discard(value);
                break;
            default:
                Eval(assignment.Target);
                Escape(value);
                break;
        }
    }

    private void EvalCapture(IFlowCaptureOperation capture)
    {
        var value = Eval(capture.Value);
        switch (value.Kind)
        {
            case FlowValueKind.Slot:
            case FlowValueKind.Parameter:
                _captureAliases[capture.Id] = value;
                break;
            case FlowValueKind.Fresh when !value.Soft:
                _captureAliases.Remove(capture.Id);
                _slotNames[capture.Id] = value.Name ?? "value";
                _state = _state.Set(capture.Id, SlotFact.Owned(value.Origin!, value.Name ?? "value"));
                break;
            default:
                break;
        }
    }

    private FlowValue ResolveCapture(CaptureId id)
    {
        if (_captureAliases.TryGetValue(id, out var alias))
        {
            return alias;
        }

        return _state.IsTracked(id) ? FlowValue.ForSlot(id, _slotNames.TryGetValue(id, out var name) ? name : "value") : FlowValue.None;
    }

    private void Assign(ILocalSymbol local, string name, FlowValue value)
    {
        if (_reporting)
        {
            foreach (var fact in _state.Get(local))
            {
                if (fact.Kind == OwnershipKind.Owned && fact.Origin is not null)
                {
                    Report(OwnershipDescriptors.NotDisposed, fact.Origin, null, fact.Name ?? name);
                }
            }
        }

        switch (value.Kind)
        {
            case FlowValueKind.Fresh:
                _state = _state.Set(local, SlotFact.Owned(value.Origin!, name));
                break;
            case FlowValueKind.Slot when !Equals(value.Slot, local) && _state.IsTracked(value.Slot!):
                var facts = _state.Get(value.Slot!);
                _state = _state.Set(local, RenameOwned(facts, name)).Set(value.Slot!, SlotFact.Transferred);
                break;
            case FlowValueKind.Slot when Equals(value.Slot, local):
                break;
            case FlowValueKind.Parameter when !_symbols.HasOwns(value.Parameter!):
                _state = _state.Set(local, SlotFact.Borrowed(value.Parameter!));
                break;
            default:
                _state = _state.Remove(local);
                break;
        }
    }

    private static ImmutableHashSet<SlotFact> RenameOwned(ImmutableHashSet<SlotFact> facts, string name) =>
        facts.Select(f => f.Kind == OwnershipKind.Owned ? f with { Name = name } : f).ToImmutableHashSet();

    private void ConsumeArguments(IMethodSymbol? method, ImmutableArray<IArgumentOperation> arguments)
    {
        foreach (var argument in arguments)
        {
            var value = Eval(argument.Value);
            var parameter = argument.Parameter;
            if (method is null || parameter is null)
            {
                Escape(value);
                continue;
            }

            if (parameter.RefKind is RefKind.Out or RefKind.Ref)
            {
                if (value.Kind == FlowValueKind.Slot)
                {
                    _state = _state.Remove(value.Slot!);
                }

                continue;
            }

            if (IsTransfer(method, parameter, arguments))
            {
                Escape(value);
            }
            else
            {
                Discard(value);
            }
        }
    }

    private bool IsTransfer(IMethodSymbol method, IParameterSymbol parameter, ImmutableArray<IArgumentOperation> arguments)
    {
        if (_symbols.HasOwns(parameter) || _symbols.HasTransfersOwnership(parameter) || _symbols.HasTransfersOwnership(method))
        {
            return true;
        }

        // Generic sinks such as List<T>.Add or Dictionary<TKey, TValue>.TryAdd store the instance.
        if (parameter.OriginalDefinition.Type is ITypeParameterSymbol || parameter.IsParams)
        {
            return true;
        }

        return _catalog.IsTransfer(method, parameter, flag => FlagValue(arguments, flag));
    }

    private static bool? FlagValue(ImmutableArray<IArgumentOperation> arguments, string flag)
    {
        foreach (var argument in arguments)
        {
            if (argument.Parameter?.Name != flag)
            {
                continue;
            }

            if (argument.Value.ConstantValue is { HasValue: true, Value: bool b })
            {
                return b;
            }

            if (argument.Parameter.HasExplicitDefaultValue && argument.Parameter.ExplicitDefaultValue is bool d && argument.IsImplicit)
            {
                return d;
            }

            // A non-constant flag: assume the instance is not handed off so the caller still has to dispose it.
            return null;
        }

        return null;
    }

    private void HandleDispose(FlowValue receiver, IInvocationOperation invocation)
    {
        var location = invocation.Syntax.GetLocation();
        switch (receiver.Kind)
        {
            case FlowValueKind.Slot:
                var slot = receiver.Slot!;
                if (!invocation.IsImplicit)
                {
                    if (_state.IsDefinitely(slot, OwnershipKind.Disposed))
                    {
                        Report(OwnershipDescriptors.DoubleDispose, location, null, receiver.Name ?? "value");
                    }
                    else if (_state.IsDefinitely(slot, OwnershipKind.Borrowed))
                    {
                        var parameter = _state.Get(slot).First().Parameter!;
                        Report(OwnershipDescriptors.BorrowedDisposed, location, parameter.Name, parameter.Name);
                    }
                }

                _state = _state.Set(slot, SlotFact.Disposed);
                break;
            case FlowValueKind.Parameter when !invocation.IsImplicit && !_symbols.HasOwns(receiver.Parameter!):
                Report(OwnershipDescriptors.BorrowedDisposed, location, receiver.Parameter!.Name, receiver.Parameter.Name);
                break;
            default:
                break;
        }
    }

    private void CheckFieldStore(IFieldSymbol field, FlowValue value, Location location)
    {
        var owned = value.Kind == FlowValueKind.Fresh
            || (value.Kind == FlowValueKind.Slot && _state.MayBe(value.Slot!, OwnershipKind.Owned));
        if (owned && _reporting)
        {
            var diagnostic = DisposeOwnershipAnalyzer.CreateFieldDiagnostic(_symbols, field, location);
            if (diagnostic is not null)
            {
                ReportOnce(diagnostic);
            }
        }
    }

    private void Escape(FlowValue value)
    {
        if (value.Kind == FlowValueKind.Slot && _state.IsTracked(value.Slot!))
        {
            _state = _state.Set(value.Slot!, SlotFact.Transferred);
        }
    }

    private void Discard(FlowValue value)
    {
        if (value.Kind == FlowValueKind.Fresh && !value.Soft && value.Origin is not null)
        {
            Report(OwnershipDescriptors.NotDisposed, value.Origin, null, value.Name ?? "value");
        }
    }

    private void Report(DiagnosticDescriptor descriptor, Location location, string? parameterName, params object[] args)
    {
        if (!_reporting)
        {
            return;
        }

        var properties = parameterName is null
            ? ImmutableDictionary<string, string?>.Empty
            : ImmutableDictionary<string, string?>.Empty.Add(DisposeOwnershipAnalyzer.ParameterProperty, parameterName);
        ReportOnce(Diagnostic.Create(descriptor, location, properties, args));
    }

    private void ReportOnce(Diagnostic diagnostic)
    {
        if (_reported.Add((diagnostic.Id, diagnostic.Location)))
        {
            _report(diagnostic);
        }
    }

    private bool IsTrackedLocal(ILocalSymbol local) =>
        !local.IsRef && !_escapedLocals.Contains(local) && IsTrackedType(local.Type);

    private bool IsTrackedType(ITypeSymbol? type) =>
        type is not null && _symbols.IsDisposableType(type) && !_catalog.IsIgnoredType(type);

    private static bool IsDisposeMethod(IMethodSymbol method) =>
        method.Parameters.IsEmpty && method.Name is "Dispose" or "DisposeAsync";
}
