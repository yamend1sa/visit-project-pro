using System.Text;
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
using Microsoft.CodeAnalysis.CSharp.Syntax;

namespace Visit.Lang;

/// <summary>Текст программы: ключ словаря, место и выражения подстановок.</summary>
internal sealed record Phrase(string File, int Line, string Key, string Arguments);

/// <summary>Русские тексты в исходниках C#: поиск и обёртка в Tr.T, Tr.F, Tr.Text.</summary>
internal sealed class Code(string file, Rules rules) : CSharpSyntaxRewriter
{
    private static readonly string[] Wrappers = ["Tr.T", "Tr.F"];
    private static readonly string[] Counters = ["Count", "Length", "IsEmpty", "Any", "IsDefaultOrEmpty"];

    /// <summary>Места, которые преобразователь не может обернуть: сравнение с образцом, атрибут, значение по умолчанию.</summary>
    public List<Phrase> Manual { get; } = [];

    public static bool Cyrillic(string text) => text.Any(c => c is >= 'А' and <= 'я' or 'ё' or 'Ё');

    /// <summary>Все русские тексты файла, кроме отмеченных правилами. Для окна берётся только уже обёрнутое.</summary>
    public static IEnumerable<Phrase> Find(string file, string source, Rules rules, bool wrapped)
    {
        foreach (var node in CSharpSyntaxTree.ParseText(source).GetRoot().DescendantNodes())
            if (Key(node) is { } key && Cyrillic(key.Text) && !rules.Russian(file, key.Text, Near(node)) && (!wrapped || Wrapped(node) || Stored(file, rules, node, key.Text)))
                yield return new(file, Row(node), key.Text, key.Arguments);
    }

    /// <summary>Содержимое словаря соответствует целому литералу или подстановочной строке с номерами вместо выражений.</summary>
    private static (string Text, string Arguments)? Key(SyntaxNode node)
    {
        if (node is LiteralExpressionSyntax l && l.IsKind(SyntaxKind.StringLiteralExpression)) return (l.Token.ValueText, "");
        if (node is not InterpolatedStringExpressionSyntax s) return null;
        var text = new StringBuilder();
        var arguments = new List<string>();
        foreach (var part in s.Contents)
            if (part is InterpolatedStringTextSyntax t) text.Append(t.TextToken.ValueText);
            else
            {
                text.Append('{').Append(arguments.Count).Append('}');
                arguments.Add(((InterpolationSyntax)part).Expression.ToString());
            }
        return (text.ToString(), string.Join(" | ", arguments));
    }

    private static int Row(SyntaxNode node) => node.GetLocation().GetLineSpan().StartLinePosition.Line + 1;

    private static string Near(SyntaxNode node) => node.SyntaxTree.GetText().Lines.GetLineFromPosition(node.SpanStart).ToString();

    private static bool Wrapped(SyntaxNode node) =>
        node.Parent is ArgumentSyntax { Parent.Parent: InvocationExpressionSyntax call } && Wrappers.Contains(call.Expression.ToString());

    private static bool Translated(SyntaxNode node) =>
        node.Parent is ArgumentSyntax { Parent.Parent: InvocationExpressionSyntax call } && call.Expression.ToString() is "Tr.Text" or "Tr.Low";

    private static bool Fixed(SyntaxNode node) => node.Ancestors().Any(a => a is AttributeSyntax or PatternSyntax or CaseSwitchLabelSyntax)
        && !node.Ancestors().TakeWhile(a => a is not (PatternSyntax or CaseSwitchLabelSyntax or AttributeSyntax)).Any(a => a is ArgumentSyntax)
        || node.Parent is EqualsValueClauseSyntax { Parent: ParameterSyntax };

    private static bool Stored(string file, Rules rules, SyntaxNode node, string text) => rules.Stored(file, text, Near(node))
        || node.AncestorsAndSelf().OfType<ArgumentSyntax>().Any(a => a.Parent?.Parent is InvocationExpressionSyntax call && call.ArgumentList.Arguments[0] == a && rules.StoredBy(file, call.Expression.ToString()));

    private ExpressionSyntax Wrap(string method, SyntaxNode original, SyntaxNode visited) =>
        SyntaxFactory.ParseExpression($"{method}({visited.WithoutTrivia().ToFullString()})").WithTriviaFrom(original);

    public override SyntaxNode? VisitLiteralExpression(LiteralExpressionSyntax node) => Literal(node, node, "Tr.T");

    public override SyntaxNode? VisitInterpolatedStringExpression(InterpolatedStringExpressionSyntax node) => Literal(node, base.VisitInterpolatedStringExpression(node)!, "Tr.F");

    private SyntaxNode Literal(SyntaxNode node, SyntaxNode visited, string method)
    {
        if (Key(node) is not { } key || !Cyrillic(key.Text) || Wrapped(node) || rules.Russian(file, key.Text, Near(node)) || Stored(file, rules, node, key.Text)) return visited;
        if (!Fixed(node)) return Wrap(method, node, visited);
        Manual.Add(new(file, Row(node), key.Text, Near(node).Trim()));
        return visited;
    }

    public override SyntaxNode? VisitInvocationExpression(InvocationExpressionSyntax node)
    {
        // Название из ядра строчными буквами: Tr.Low оставляет прописными сокращения вроде PoE.
        if (node.Expression is MemberAccessExpressionSyntax { Name.Identifier.Text: "ToLowerInvariant" or "ToLower" } lower && node.ArgumentList.Arguments.Count == 0
            && lower.Expression is InvocationExpressionSyntax inner && rules.Core(file, inner.Expression + "()", Near(node)))
            return Wrap("Tr.Low", node, base.VisitInvocationExpression(inner)!);
        var visited = base.VisitInvocationExpression(node)!;
        return !Translated(node) && rules.Core(file, node.Expression + "()", Near(node)) ? Wrap("Tr.Text", node, visited) : visited;
    }

    public override SyntaxNode? VisitMemberAccessExpression(MemberAccessExpressionSyntax node)
    {
        var visited = base.VisitMemberAccessExpression(node)!;
        if (Translated(node)) return visited;
        // Метод ядра передан целиком: Select(EquipmentEditor.TypeName).
        if (node.Parent is ArgumentSyntax && rules.Core(file, node + "()", Near(node))) return Wrap("x => Tr.Text", node, SyntaxFactory.ParseExpression($"{node.WithoutTrivia()}(x)"));
        if (!rules.Core(file, node.ToString(), Near(node))) return visited;
        switch (node.Parent)
        {
            case MemberAccessExpressionSyntax outer when Counters.Contains(outer.Name.Identifier.Text): return visited;
            case AssignmentExpressionSyntax a when a.Left == node: return visited;
            case IsPatternExpressionSyntax { Pattern: ConstantPatternSyntax or UnaryPatternSyntax or RecursivePatternSyntax { Designation: null } }: return visited;
            case BinaryExpressionSyntax b when b.Kind() is SyntaxKind.EqualsExpression or SyntaxKind.NotEqualsExpression: return visited;
            default: return Wrap("Tr.Text", node, visited);
        }
    }

    // Обёрнутый текст вычисляется при запуске и константой быть не может.
    public override SyntaxNode? VisitFieldDeclaration(FieldDeclarationSyntax node)
    {
        var visited = (FieldDeclarationSyntax)base.VisitFieldDeclaration(node)!;
        int at = visited.Modifiers.IndexOf(SyntaxKind.ConstKeyword);
        if (at < 0 || !Changed(node.Declaration, visited.Declaration)) return visited;
        var old = visited.Modifiers[at];
        return visited.WithModifiers(visited.Modifiers.RemoveAt(at).InsertRange(at, [SyntaxFactory.Token(old.LeadingTrivia, SyntaxKind.StaticKeyword, SyntaxFactory.TriviaList(SyntaxFactory.Space)), SyntaxFactory.Token(SyntaxFactory.TriviaList(), SyntaxKind.ReadOnlyKeyword, old.TrailingTrivia)]));
    }

    public override SyntaxNode? VisitLocalDeclarationStatement(LocalDeclarationStatementSyntax node)
    {
        var visited = (LocalDeclarationStatementSyntax)base.VisitLocalDeclarationStatement(node)!;
        int at = visited.Modifiers.IndexOf(SyntaxKind.ConstKeyword);
        if (at < 0 || !Changed(node.Declaration, visited.Declaration)) return visited;
        var old = visited.Modifiers[at];
        return visited.WithModifiers(visited.Modifiers.RemoveAt(at)).WithLeadingTrivia(old.LeadingTrivia);
    }

    private static bool Changed(SyntaxNode a, SyntaxNode b) => a.ToFullString() != b.ToFullString();
}
