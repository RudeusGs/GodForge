using GodForge.Application.Common.Models.Analysis;
using GodForge.Infrastructure.Analysis;
using GodForge.Infrastructure.Analysis.Gdscript;

namespace GodForge.UnitTests.Infrastructure.Analysis.Gdscript;

public sealed class GdscriptCodeIntelligenceTests
{
    private static CodeIntelligenceResult Analyze(
        IReadOnlyDictionary<string, string> files,
        string? projectRoot = null,
        IReadOnlyCollection<string>? autoloads = null,
        IReadOnlyDictionary<string, string>? autoloadFiles = null)
        => new GdscriptCodeIntelligencePipeline().Analyze(files, projectRoot, autoloads, autoloadFiles);

    private static ParsedCodeSymbol Symbol(CodeIntelligenceResult result, string qualifiedName)
        => result.Symbols.Single(s => s.QualifiedName == qualifiedName);

    private static ParsedCodeReference Reference(CodeIntelligenceResult result, string filePath, int line, string name)
        => result.References.Single(r =>
            r.SourceFilePath == filePath &&
            r.Range.StartLine == line &&
            r.TargetName == name);

    // ---------------------------------------------------------------- symbols

    [Fact]
    public void Extract_DeclaresClassSignalExportedPropertyAndFunctions()
    {
        var source = """
            class_name PlayerController
            extends CharacterBody2D

            signal health_changed(new_value: int)

            const MAX_SPEED = 400.0

            @export var max_health: int = 100

            var velocity := Vector2.ZERO

            func take_damage(amount: int) -> void:
                health_changed.emit(amount)

            static func create() -> PlayerController:
                return null
            """;

        var result = Analyze(new Dictionary<string, string> { ["scripts/player.gd"] = source });

        Assert.Equal("PlayerController", Symbol(result, "PlayerController").Kind == CodeSymbolKinds.Class
            ? "PlayerController"
            : null);

        var signal = result.Symbols.Single(s => s.Name == "health_changed");
        Assert.Equal(CodeSymbolKinds.Signal, signal.Kind);
        Assert.Equal(4, signal.DeclarationRange.StartLine);

        var exported = result.Symbols.Single(s => s.Name == "max_health");
        Assert.Equal(CodeSymbolKinds.ExportedProperty, exported.Kind);
        Assert.Equal("int", exported.DeclaredType);

        var member = result.Symbols.Single(s => s.Name == "velocity");
        Assert.Equal(CodeSymbolKinds.MemberVariable, member.Kind);

        var constant = result.Symbols.Single(s => s.Name == "MAX_SPEED");
        Assert.Equal(CodeSymbolKinds.Constant, constant.Kind);

        var method = result.Symbols.Single(s => s.Name == "take_damage");
        Assert.Equal(CodeSymbolKinds.Method, method.Kind);
        Assert.Contains("amount", method.Signature ?? string.Empty, StringComparison.Ordinal);

        var staticMethod = result.Symbols.Single(s => s.Name == "create");
        Assert.Equal(CodeSymbolKinds.StaticMethod, staticMethod.Kind);
    }

    [Fact]
    public void Extract_DistinguishesLocalVariableFromMemberVariable()
    {
        var source = """
            var health = 100

            func test():
                var health = 10
                print(health)
            """;

        var result = Analyze(new Dictionary<string, string> { ["a.gd"] = source });

        var member = result.Symbols.Single(s => s.Name == "health" && s.Kind == CodeSymbolKinds.MemberVariable);
        var local = result.Symbols.Single(s => s.Name == "health" && s.Kind == CodeSymbolKinds.LocalVariable);

        Assert.NotEqual(member.SymbolId, local.SymbolId);
        Assert.Equal("health", member.QualifiedName);
        Assert.Equal("test.health", local.QualifiedName);
    }

    [Fact]
    public void Extract_HandlesInnerClassAndNestedScope()
    {
        var source = """
            class Weapon:
                var damage := 10

                func strike():
                    return damage
            """;

        var result = Analyze(new Dictionary<string, string> { ["w.gd"] = source });

        var inner = result.Symbols.Single(s => s.Name == "Weapon");
        Assert.Equal(CodeSymbolKinds.InnerClass, inner.Kind);

        var damage = result.Symbols.Single(s => s.Name == "damage");
        Assert.Equal("Weapon.damage", damage.QualifiedName);

        var strike = result.Symbols.Single(s => s.Name == "strike");
        Assert.Equal("Weapon.strike", strike.QualifiedName);
    }

    [Fact]
    public void Extract_IdentifiesParametersAsSymbols()
    {
        var source = """
            func apply(amount: int, factor: float = 1.0):
                pass
            """;

        var result = Analyze(new Dictionary<string, string> { ["a.gd"] = source });

        var amount = result.Symbols.Single(s => s.Name == "amount");
        Assert.Equal(CodeSymbolKinds.Parameter, amount.Kind);
        Assert.Equal("int", amount.DeclaredType);
        Assert.Equal("apply.amount", amount.QualifiedName);

        var factor = result.Symbols.Single(s => s.Name == "factor");
        Assert.Equal("float", factor.DeclaredType);
    }

    // ------------------------------------------------------------- references

    [Fact]
    public void Reference_ClassifiesMemberAccessAsReadWriteOrReadWrite()
    {
        var source = """
            func run():
                var value = health
                health = 50
                health -= damage
            """;

        var result = Analyze(new Dictionary<string, string> { ["a.gd"] = source });

        var read = result.References.Single(r => r.TargetName == "health" && r.Range.StartLine == 2);
        Assert.Equal(CodeReferenceKinds.PropertyRead, read.ReferenceKind);

        var write = result.References.Single(r => r.TargetName == "health" && r.Range.StartLine == 3);
        Assert.Equal(CodeReferenceKinds.PropertyWrite, write.ReferenceKind);

        var compound = result.References.Single(r => r.TargetName == "health" && r.Range.StartLine == 4);
        Assert.Equal(CodeReferenceKinds.PropertyReadWrite, compound.ReferenceKind);
    }

    [Fact]
    public void Reference_RecordsExactIdentifierRange()
    {
        var source = """
            func run():
                do_work(1)
            """;

        var result = Analyze(new Dictionary<string, string> { ["a.gd"] = source });

        var call = result.References.Single(r => r.TargetName == "do_work");
        Assert.Equal(2, call.IdentifierRange.StartLine);
        Assert.Equal(5, call.IdentifierRange.StartColumn);
        Assert.Equal(12, call.IdentifierRange.EndColumn);
    }

    [Fact]
    public void Reference_DetectsSignalEmitAndConnect()
    {
        var source = """
            signal health_changed

            func run():
                health_changed.emit(5)
                health_changed.connect(on_health_changed)

            func on_health_changed(value):
                pass
            """;

        var result = Analyze(new Dictionary<string, string> { ["a.gd"] = source });

        var emit = result.References.Single(r => r.ReferenceKind == CodeReferenceKinds.SignalEmit);
        Assert.Equal("health_changed", emit.TargetName);
        Assert.Equal(4, emit.Range.StartLine);

        var connect = result.References.Single(r => r.ReferenceKind == CodeReferenceKinds.SignalConnect);
        Assert.Equal("health_changed", connect.TargetName);
        Assert.Equal(5, connect.Range.StartLine);

        var callback = result.References.Single(r => r.ReferenceKind == CodeReferenceKinds.CallbackReference);
        Assert.Equal("on_health_changed", callback.TargetName);
    }

    [Fact]
    public void Reference_DetectsResourceLoadWithExactTarget()
    {
        var source = """
            const Enemy = preload("res://scripts/enemy.gd")

            func run():
                var e = Enemy.new()
            """;

        var result = Analyze(new Dictionary<string, string>
        {
            ["scripts/player.gd"] = source,
            ["scripts/enemy.gd"] = "extends Node\n"
        }, projectRoot: null);

        var load = result.References.Single(r => r.ReferenceKind == CodeReferenceKinds.ResourceLoad);
        Assert.Equal(CodeResolutionStatuses.Resolved, load.ResolutionStatus);
        Assert.Equal("scripts/enemy.gd", load.TargetFilePath);
    }

    [Fact]
    public void Reference_DoesNotTreatCommentsOrStringsAsCode()
    {
        var source = """
            # func fake_call()
            func run():
                var text = "not_a_real_call()"
            """;

        var result = Analyze(new Dictionary<string, string> { ["a.gd"] = source });

        Assert.DoesNotContain(result.References, r => r.TargetName == "fake_call");
    }

    // -------------------------------------------------------------- resolution

    [Fact]
    public void Resolve_ResolvesMemberCallThroughDeclaredType()
    {
        var files = new Dictionary<string, string>
        {
            ["scripts/player.gd"] = """
                extends Node

                var inventory: Inventory = null

                func collect_item(item):
                    inventory.add_item(item)
                """,
            ["scripts/inventory.gd"] = """
                class_name Inventory

                func add_item(item):
                    pass
                """
        };

        var result = Analyze(files);

        var call = result.References.Single(r => r.TargetName == "Inventory.add_item");
        Assert.Equal(CodeResolutionStatuses.Resolved, call.ResolutionStatus);
        Assert.Equal("scripts/inventory.gd", call.TargetFilePath);
        Assert.Contains("declared_type", call.EvidenceJson ?? string.Empty, StringComparison.Ordinal);
    }

    [Fact]
    public void Resolve_DoesNotLinkIdenticallyNamedMethodsOfUnrelatedClasses()
    {
        var files = new Dictionary<string, string>
        {
            ["scripts/player.gd"] = """
                extends Node

                func collect_item(item):
                    other.add_item(item)
                """,
            ["scripts/inventory.gd"] = """
                class_name Inventory

                func add_item(item):
                    pass
                """
        };

        var result = Analyze(files);

        var call = result.References.Single(r => r.TargetName == "add_item");
        Assert.NotEqual(CodeResolutionStatuses.Resolved, call.ResolutionStatus);
    }

    [Fact]
    public void Resolve_ReportsUntypedReceiverAsDynamic()
    {
        var files = new Dictionary<string, string>
        {
            ["scripts/player.gd"] = """
                extends Node

                var inventory = null

                func collect_item(item):
                    inventory.add_item(item)
                """,
            ["scripts/inventory.gd"] = """
                class_name Inventory

                func add_item(item):
                    pass
                """
        };

        var result = Analyze(files);

        var call = result.References.Single(r => r.TargetName == "add_item");
        Assert.Equal(CodeResolutionStatuses.Dynamic, call.ResolutionStatus);
    }

    [Fact]
    public void Resolve_LocalVariableShadowsMemberVariable()
    {
        var source = """
            var health = 100

            func test():
                var health = 10
                print(health)
            """;

        var result = Analyze(new Dictionary<string, string> { ["a.gd"] = source });

        var local = result.Symbols.Single(s => s.Name == "health" && s.Kind == CodeSymbolKinds.LocalVariable);
        var member = result.Symbols.Single(s => s.Name == "health" && s.Kind == CodeSymbolKinds.MemberVariable);

        var usage = result.References.Single(r => r.TargetName == "test.health");

        // The read resolves to the local declaration, because the local shadows
        // the member variable of the same name.
        Assert.Equal(local.SymbolId, usage.TargetSymbolId);
        Assert.NotEqual(local.SymbolId, member.SymbolId);
        Assert.Equal(CodeResolutionStatuses.Resolved, usage.ResolutionStatus);
    }

    [Fact]
    public void Resolve_OutOfScopeLocalDoesNotHideMemberInAnotherFunction()
    {
        var result = Analyze(new Dictionary<string, string> { ["a.gd"] = """
            var health = 100
            func first():
                var health = 10
                print(health)
            func second():
                health -= 20
            """ });
        var member = result.Symbols.Single(s => s.Name == "health" && s.Kind == CodeSymbolKinds.MemberVariable);
        Assert.Contains(result.References, r => r.Range.StartLine == 6 && r.TargetSymbolId == member.SymbolId);
    }

    [Fact]
    public void Resolve_UnqualifiedCallDoesNotTargetUnrelatedSameNameFunction()
    {
        var result = Analyze(new Dictionary<string, string>
        {
            ["player.gd"] = "func test():\n    attack()\n",
            ["enemy.gd"] = "func attack():\n    pass\n"
        });
        var reference = result.References.Single(r => r.SourceFilePath == "player.gd" && r.TargetName == "attack");
        Assert.Null(reference.TargetSymbolId);
        Assert.Equal(CodeResolutionStatuses.Unresolved, reference.ResolutionStatus);
    }

    [Fact]
    public void Resolve_ReportsMultipleCandidatesForAmbiguousClassName()
    {
        var files = new Dictionary<string, string>
        {
            ["a/one.gd"] = "class_name Widget\n",
            ["b/two.gd"] = "class_name Widget\n",
            ["c/use.gd"] = """
                extends Node

                func build():
                    var w = Widget.new()
                """
        };

        var result = Analyze(files);

        var reference = result.References.Single(r => r.TargetName == "Widget");
        Assert.Equal(CodeResolutionStatuses.MultipleCandidates, reference.ResolutionStatus);
        Assert.Equal(2, reference.CandidateCount);
    }

    [Fact]
    public void Resolve_ResolvesInheritanceThroughClassName()
    {
        var files = new Dictionary<string, string>
        {
            ["scripts/enemy.gd"] = """
                extends CharacterBody2D

                class_name Enemy
                """
        };

        var result = Analyze(files);

        var inheritance = result.References.Single(r => r.ReferenceKind == CodeReferenceKinds.Inheritance);
        Assert.Equal("CharacterBody2D", inheritance.TargetName);
        Assert.Equal(CodeResolutionStatuses.External, inheritance.ResolutionStatus);
    }

    // ----------------------------------------------------------------- modules

    [Fact]
    public void ModuleProjection_DerivesModulesFromDirectoryStructure()
    {
        var files = new Dictionary<string, string>
        {
            ["game/scripts/player.gd"] = "extends Node\n",
            ["game/scripts/enemy.gd"] = "extends Node\n",
            ["game/scenes/main.tscn"] = "[gd_scene format=3]\n"
        };

        var result = Analyze(files, projectRoot: "game");

        var module = result.Modules.Single(m => m.ModuleKey == "scripts");
        Assert.Equal("scripts", module.Label);
        Assert.Equal(2, module.FileCount);

        var scenes = result.Modules.Single(m => m.ModuleKey == "scenes");
        Assert.Equal(1, scenes.FileCount);
    }

    [Fact]
    public void ModuleProjection_AggregatesRealCrossModuleEdges()
    {
        var files = new Dictionary<string, string>
        {
            ["game/scripts/player.gd"] = """
                extends Node

                var inventory: Inventory = null

                func collect(item):
                    inventory.add_item(item)
                """,
            ["game/core/inventory.gd"] = """
                class_name Inventory

                func add_item(item):
                    pass
                """
        };

        var result = Analyze(files, projectRoot: "game");

        var edge = result.ModuleEdges.Single(e =>
            e.SourceModuleKey == "scripts" &&
            e.TargetModuleKey == "core" &&
            e.RelationKind == CodeReferenceKinds.MethodCall);

        Assert.Equal(1, edge.ReferenceCount);
        Assert.Equal(1, edge.FileEdgeCount);
    }

    // ------------------------------------------------------------ tokenization

    [Fact]
    public void Tokenizer_HandlesCrLfAndLfIdentically()
    {
        var lf = "func run():\n\tpass\n";
        var crlf = "func run():\r\n\tpass\r\n";

        var tokenizer = new GdscriptTokenizer();
        var lfTokens = tokenizer.Tokenize(lf);
        var crlfTokens = tokenizer.Tokenize(crlf);

        Assert.Equal(lfTokens.Count, crlfTokens.Count);
        for (var i = 0; i < lfTokens.Count; i++)
        {
            Assert.Equal(lfTokens[i].Kind, crlfTokens[i].Kind);
            Assert.Equal(lfTokens[i].Line, crlfTokens[i].Line);
            Assert.Equal(lfTokens[i].Column, crlfTokens[i].Column);
        }
    }

    [Fact]
    public void Tokenizer_HandlesUnicodeColumnsAsUtf16CodeUnits()
    {
        var source = "var emoji = \"\U0001F600\"\n";
        var tokenizer = new GdscriptTokenizer();
        var tokens = tokenizer.Tokenize(source);

        var literal = tokens.Single(t => t.Kind == GdTokenKind.StringLiteral);
        // The emoji is a surrogate pair in UTF-16, so it occupies two columns.
        Assert.Equal(17, literal.EndColumn);
        // The literal text is the raw source slice, so the surrogate pair is
        // preserved exactly.
        Assert.Equal("\"\U0001F600\"", literal.Text);
    }

    [Fact]
    public void Tokenizer_HandlesMultiLineTripleQuotedStrings()
    {
        var source = "var doc = \"\"\"\nline one\nline two\n\"\"\"\nvar after = 1\n";
        var tokenizer = new GdscriptTokenizer();
        var tokens = tokenizer.Tokenize(source);

        var literal = tokens.Single(t => t.Kind == GdTokenKind.StringLiteral);
        Assert.Equal(1, literal.Line);
        Assert.Equal(4, literal.EndLine);

        // The declaration after the string is still tokenized.
        Assert.Contains(tokens, t => t.Text == "after");
    }

    [Fact]
    public void SymbolIdentity_IsStableAndNameIndependent()
    {
        var source = """
            func take_damage():
                pass
            """;

        var first = Analyze(new Dictionary<string, string> { ["a.gd"] = source });
        var second = Analyze(new Dictionary<string, string> { ["a.gd"] = source });
        var third = Analyze(new Dictionary<string, string> { ["b.gd"] = source });

        var idFirst = first.Symbols.Single(s => s.Name == "take_damage").SymbolId;
        var idSecond = second.Symbols.Single(s => s.Name == "take_damage").SymbolId;
        var idThird = third.Symbols.Single(s => s.Name == "take_damage").SymbolId;

        Assert.Equal(idFirst, idSecond);
        Assert.NotEqual(idFirst, idThird);
    }
}
