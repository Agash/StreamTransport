using System.Text.RegularExpressions;

// What the generator writes, as the Windows packages take it.
static partial class GeneratedCode
{
    public static string Adapt(Bindings bindings, string type, string text)
    {
        if (bindings.Interfaces.TryGetValue(type, out string[]? kept))
        {
            text = KeepMethods(type, kept, text);
        }

        text = Identifier().Replace(text, string.Empty);
        text = text.Replace("Do not edit.\n\n\n", "Do not edit.\n\n", StringComparison.Ordinal);
        text = text.Replace(";\n\n}", ";\n}", StringComparison.Ordinal);

        // An unsafe type has no meaning under C# 15's memory safety rules: the members carry it.
        text = text.Replace(
            "[return: NativeTypeName(\"HRESULT\")]",
            "[return: HRESULT]",
            StringComparison.Ordinal
        );
        text = NativeTypeName().Replace(text, string.Empty);
        text = text.Replace(" unsafe partial ", " partial ", StringComparison.Ordinal);
        text = FlagEnum().Replace(text, "[System.Flags]\n$0");
        text = OverlappingField()
            .Replace(
                text,
                "${indent}/// <remarks>Shares its bytes with the other fields, all of them plain numbers and pointers.</remarks>\n"
                    + "${indent}${offset}\n${indent}public safe "
            );
        return Function().Replace(text, MarkFunction);
    }

    // An interface with only the methods called. Each calls through the slot clang computed for it, so the
    // table stays whole.
    private static string KeepMethods(string type, string[] kept, string text)
    {
        Dictionary<string, bool> wanted = kept.ToDictionary(
            static name => name.TrimEnd('?'),
            static name => name.EndsWith('?'),
            StringComparer.Ordinal
        );
        text = Method()
            .Replace(text, method =>
                wanted.Remove(method.Groups["name"].Value, out bool returnsResult)
                    ? Rewrite(method, returnsResult)
                    : string.Empty
            );
        return wanted.Count == 0
            ? text.Replace("\n\n}", "\n}", StringComparison.Ordinal)
            : throw new InvalidOperationException(
                $"{type} has no method {string.Join(", ", wanted.Keys)}."
            );
    }

    // A method that says what its caller owes, throws on failure or returns the result, and takes what C++
    // takes by reference as an in parameter.
    private static string Rewrite(Match method, bool returnsResult)
    {
        string parameters = method.Groups["parameters"].Value;
        string call = method.Groups["call"].Value;
        List<string> pinned = [];
        foreach (Match reference in Reference().Matches(parameters))
        {
            string type = reference.Groups["type"].Value;
            string name = reference.Groups["name"].Value;
            parameters = parameters.Replace(
                reference.Value,
                $"in {type} {name}",
                StringComparison.Ordinal
            );
            call = Regex.Replace(call, $@"(?<=, ){name}(?=[,)])", $"{name}Pointer");
            pinned.Add($"fixed ({type}* {name}Pointer = &{name})");
        }

        bool hasResult = method
            .Groups["attributes"]
            .Value.Contains("HRESULT", StringComparison.Ordinal);
        string returned =
            !hasResult ? method.Groups["returned"].Value
            : returnsResult ? "HResult"
            : "void";
        string[] body =
            hasResult && returnsResult ? [$"return new HResult(unsafe({call}));"]
            : hasResult ? [$"new HResult(unsafe({call})).ThrowIfFailed();"]
            : returned == "void" ? ["unsafe", "{", $"    {call};", "}"]
            : [$"return unsafe({call});"];
        if (pinned.Count > 0)
        {
            body = [.. pinned, "{", .. body.Select(static line => $"    {line}"), "}"];
        }

        string local = method.Groups["local"].Value;
        return "    /// <safety>The object is alive, and every pointer is one the documentation of the method allows.</safety>\n"
            + "    [MethodImpl(MethodImplOptions.AggressiveInlining)]\n"
            + $"    public unsafe {returned} {method.Groups["name"].Value}({parameters})\n    {{\n"
            + local
            + string.Concat(body.Select(static line => $"        {line}\n"))
            + "    }\n\n";
    }

    private static string MarkFunction(Match function)
    {
        string returned = function.Groups["result"].Success
            ? "HResult"
            : function.Groups["returned"].Value;
        string rest = function.Groups["rest"].Value;
        bool pointers = rest.Contains('*', StringComparison.Ordinal);
        string safety = pointers
            ? "Every pointer is one the documentation of the function allows, and stays valid for the call."
            : "The function takes no pointer.";
        return $"    /// <safety>{safety}</safety>\n    {function.Groups["import"].Value}\n"
            + $"    public static {(pointers ? "unsafe" : "safe")} extern {returned} {rest}";
    }

    // Each interface carries its identifier as its [Guid], so the constants say it a second time.
    [GeneratedRegex(
        @"^    public static readonly Guid (?:IID|CLSID)_[^\n]*\n\n?",
        RegexOptions.Multiline
    )]
    private static partial Regex Identifier();

    [GeneratedRegex(
        @"^(?<attributes>(?:    \[[^\n]*\n)*)    public (?<returned>[^\n(]*?) (?<name>\w+)\((?<parameters>[^\n]*)\)\n    \{\n(?<local>        \w+ result;\n)?        (?:return )?(?<call>\*?\(\(delegate\* unmanaged[^\n]*);\n    \}\n\n?",
        RegexOptions.Multiline
    )]
    private static partial Regex Method();

    [GeneratedRegex(@"\[NativeTypeName\(""const \w+ &""\)\] (?<type>\w+)\* (?<name>\w+)")]
    private static partial Regex Reference();

    [GeneratedRegex(
        @"^    (?<import>\[DllImport[^\n]*\])\n(?<result>    \[return: HRESULT\]\n)?    public static extern (?<returned>\w+\*?) (?<rest>[^\n]*;)",
        RegexOptions.Multiline
    )]
    private static partial Regex Function();

    [GeneratedRegex(
        @"^(?<indent> +)(?<offset>\[FieldOffset\(\d+\)\])\n\k<indent>public ",
        RegexOptions.Multiline
    )]
    private static partial Regex OverlappingField();

    [GeneratedRegex(
        @"^internal enum \w*?(?:FLAGS?|STATES|SUPPORT\d|CLSCTX)(?= |\n)",
        RegexOptions.Multiline
    )]
    private static partial Regex FlagEnum();

    // The names of the native types: a line of their own above a member, or in front of a parameter. The one
    // that tells a function's result from a number stays in short form for the step after it.
    [GeneratedRegex(
        @"^ *\[(?:return: )?NativeTypeName\([^\n]*?""\)\]\n|(?<=[(,] ?)\[NativeTypeName\(""[^""]*""\)\] ",
        RegexOptions.Multiline
    )]
    private static partial Regex NativeTypeName();
}
