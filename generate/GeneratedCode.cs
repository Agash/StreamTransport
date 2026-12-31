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
        text = BlankLines().Replace(text, "\n\n");
        text = text.Replace(";\n\n}", ";\n}", StringComparison.Ordinal);

        // An unsafe type has no meaning under C# 15's memory safety rules: the members carry it.
        text = text.Replace(
            "[return: NativeTypeName(\"HRESULT\")]",
            "[return: HRESULT]",
            StringComparison.Ordinal
        );
        text = NativeTypeName().Replace(text, string.Empty);
        text = ForwardDeclaration().Replace(text, string.Empty);
        text = text.Replace(" unsafe partial ", " ", StringComparison.Ordinal);
        text = text.Replace(" partial ", " ", StringComparison.Ordinal);
        text = SequentialStruct().Replace(text, "[StructLayout(LayoutKind.Sequential)]\n$0");
        text = Slot().Replace(text, ")$1)(");
        text = ForcedWidth().Replace(text, string.Empty);
        text = Value()
            .Replace(text, static value =>
                $" = {Simplify(value.Groups["value"].Value)}{value.Groups["end"].Value}"
            );
        text = FlagEnum().Replace(text, "[Flags]\n$0");
        text = OverlappingField()
            .Replace(
                text,
                "${indent}/// <remarks>Shares its bytes with the other fields, all of them plain numbers and pointers.</remarks>\n"
                    + "${indent}${offset}\n${indent}public safe "
            );
        if (type == "NativeMethods")
        {
            text = text.Replace(
                "\n\nnamespace ",
                string.Concat(bindings.FunctionsUse.Select(static used => $"\nusing {used};"))
                    + "\n\nnamespace ",
                StringComparison.Ordinal
            );
        }

        text = Function().Replace(text, MarkFunction);
        return WithUsings(type == "NativeMethods" ? WithConstantsFirst(text) : text);
    }

    // A constant as a person writes it: the headers put parentheses around everything, and C casts numbers.
    private static string Simplify(string value)
    {
        string before;
        do
        {
            before = value;
            value = NumberInParentheses().Replace(value, "$1");
            value = UnsignedNumber().Replace(value, "$1U");
            value = Combination().Replace(value, "$1");
            value = value.EndsWith(" + 0", StringComparison.Ordinal) ? value[..^4] : value;
        } while (value != before);

        return value;
    }

    private static string WithConstantsFirst(string text)
    {
        string constants = string.Concat(
            Constant().Matches(text).Select(static match => $"{match.Value.TrimEnd()}\n\n")
        );
        text = Constant()
            .Replace(text, string.Empty)
            .Replace("\n\n}", "\n}", StringComparison.Ordinal);
        int body = text.IndexOf("\n{\n", StringComparison.Ordinal) + 3;
        return text[..body] + constants + text[body..];
    }

    // The namespaces the text uses, whichever clang left.
    private static string WithUsings(string text)
    {
        // The project imports System itself.
        text = text.Replace("using System;\n", string.Empty, StringComparison.Ordinal);
        foreach (
            (string used, string names) in (ReadOnlySpan<(string, string)>)
                [
                    ("System.Runtime.CompilerServices", @"\b(?:MethodImpl|InlineArray|Unsafe)\b"),
                    (
                        "System.Runtime.InteropServices",
                        @"\[(?:Guid|DllImport|StructLayout|FieldOffset)\b"
                    ),
                ]
        )
        {
            string line = $"using {used};\n";
            text = text.Replace(line, string.Empty, StringComparison.Ordinal);
            if (Regex.IsMatch(text, names))
            {
                text = text.Replace("CS0649\n\n", $"CS0649\n\n{line}", StringComparison.Ordinal);
            }
        }

        return BlankLines().Replace(Usings().Replace(text, Sorted), "\n\n");
    }

    private static string Sorted(Match usings) =>
        string.Join(
            '\n',
            usings
                .Value.TrimEnd()
                .Split('\n')
                .OrderBy(static line => line.TrimEnd(';'), StringComparer.Ordinal)
        ) + "\n\n";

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
            + $"    public static extern {(pointers ? "unsafe" : "safe")} {returned} {rest}";
    }

    // A class the header names before it defines it comes out twice.
    [GeneratedRegex(
        @"^internal partial struct (\w+)\n\{\n\}\n\n(?=\[Guid[^\n]*\ninternal partial struct \1\n)",
        RegexOptions.Multiline
    )]
    private static partial Regex ForwardDeclaration();

    [GeneratedRegex(@"\n{3,}")]
    private static partial Regex BlankLines();

    [GeneratedRegex(@"(?:^using [^\n]*;\n)+\n*", RegexOptions.Multiline)]
    private static partial Regex Usings();

    [GeneratedRegex(@"(?<!StructLayout[^\n]*\n)^internal struct ", RegexOptions.Multiline)]
    private static partial Regex SequentialStruct();

    [GeneratedRegex(@"\)\((lpVtbl\[\d+\])\)\)\(")]
    private static partial Regex Slot();

    // A member that only makes a C compiler choose 32 bits.
    [GeneratedRegex(@"^    \w+_FORCE_(?:DWORD|UINT) = [^\n]*\n", RegexOptions.Multiline)]
    private static partial Regex ForcedWidth();

    [GeneratedRegex(@"^    public const [^\n]*\n\n?", RegexOptions.Multiline)]
    private static partial Regex Constant();

    [GeneratedRegex(
        @"(?<=^    (?:public const \w+ )?\w+) = (?<value>[^\n""]*?)(?<end>[,;])$",
        RegexOptions.Multiline
    )]
    private static partial Regex Value();

    [GeneratedRegex(@"(?<!\w)\((\w+)\)(?!\w|\()")]
    private static partial Regex NumberInParentheses();

    [GeneratedRegex(@"\(uint\)(0x[0-9A-Fa-f]+|\d+)\b")]
    private static partial Regex UnsignedNumber();

    // Numbers that are joined, added or shifted need no parentheses among each other.
    [GeneratedRegex(@"(?<!\w)\((\w+(?: (?:[|+]|<<) \w+)*)\)(?!\w)(?=$| [|+])")]
    private static partial Regex Combination();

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
