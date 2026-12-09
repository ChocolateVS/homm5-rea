using System.Reflection;
using System.Text;
using H5.Adventure.AI;
using H5.Adventure.State;

namespace H5.Adventure.Tests;

/// <summary>
/// src/H5.Adventure/AI/StateCopy.Generated.cs is written by <see cref="StateCopyGenerator"/> from the state types (the
/// same fields <see cref="StateCopy"/>'s reflection path copies). This test fails when the state types changed and the
/// file was not regenerated: run it once with H5_REGEN_STATECOPY=1 to rewrite the file.
/// </summary>
public class StateCopyGeneratedTests
{
    [Fact]
    public void Generated_copiers_match_the_state_types()
    {
        string path = Path.Combine(RepoRoot(), "src", "H5.Adventure", "AI", "StateCopy.Generated.cs");
        string text = StateCopyGenerator.Generate();
        if (Environment.GetEnvironmentVariable("H5_REGEN_STATECOPY") == "1") File.WriteAllText(path, text);
        Assert.True(File.Exists(path), "StateCopy.Generated.cs is missing: run this test with H5_REGEN_STATECOPY=1");
        Assert.True(File.ReadAllText(path).ReplaceLineEndings("\n") == text.ReplaceLineEndings("\n"),
            "StateCopy.Generated.cs is out of date: run StateCopyGeneratedTests with H5_REGEN_STATECOPY=1");
    }

    [Fact]
    public void Every_state_type_has_a_generated_copier()
    {
        // The copier of every type the generator reached is the generated one (no reflection / expression trees).
        foreach (var t in StateCopyGenerator.Reached().Where(StateCopyGenerator.Nameable))
            Assert.True(StateCopy.HasGeneratedCopier(t), $"no generated copier for {t}");
    }

    static string RepoRoot()
    {
        for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
            if (File.Exists(Path.Combine(d.FullName, "H5Reborn.sln"))) return d.FullName;
        throw new InvalidOperationException("H5Reborn.sln not found above " + AppContext.BaseDirectory);
    }
}

/// <summary>Writes StateCopy.Generated.cs: straight-line copiers for the types <see cref="StateCopy"/> reaches from the
/// adventure state, so the browser build (where .NET runs compiled expression trees and reflection-made generic
/// instantiations in its interpreter) copies with ahead-of-time compiled code. Same fields, same order, same result as
/// the reflection path.</summary>
public static class StateCopyGenerator
{
    static readonly Type[] Roots = { typeof(AdvState), typeof(HeroState), typeof(ObjState) };

    static bool IsCollection(Type t, out string? method, out Type[] args)
    {
        method = null; args = Type.EmptyTypes;
        if (t.IsArray) { if (t.GetArrayRank() != 1) return false; method = "CopyArray"; args = new[] { t.GetElementType()! }; return true; }
        if (!t.IsGenericType) return false;
        var def = t.GetGenericTypeDefinition();
        args = t.GetGenericArguments();
        method = def == typeof(List<>) ? "CopyList" : def == typeof(HashSet<>) ? "CopySet" : def == typeof(Dictionary<,>) ? "CopyDict" : null;
        return method != null;
    }

    static IEnumerable<FieldInfo> Mutable(Type t) => StateCopy.InstanceFields(t).Where(f => !StateCopy.IsImmutableType(f.FieldType));

    static List<Type>? _concrete;
    /// <summary>Concrete types of the H5 assemblies a value of <paramref name="t"/> can be.</summary>
    static IEnumerable<Type> Implementations(Type t)
    {
        _concrete ??= AppDomain.CurrentDomain.GetAssemblies().Where(a => a.GetName().Name!.StartsWith("H5.", StringComparison.Ordinal)
                && !a.GetName().Name!.EndsWith(".Tests", StringComparison.Ordinal))
            .SelectMany(a => { try { return a.GetTypes(); } catch (ReflectionTypeLoadException e) { return e.Types.OfType<Type>(); } })
            .Where(x => !x.IsAbstract && !x.IsInterface && !x.ContainsGenericParameters).ToList();
        return _concrete.Where(t.IsAssignableFrom);
    }

    /// <summary>Every non-immutable type the copy can meet, from the roots.</summary>
    public static List<Type> Reached()
    {
        var seen = new HashSet<Type>();
        var queue = new Queue<Type>(Roots);
        while (queue.Count > 0)
        {
            var t = queue.Dequeue();
            if (t == typeof(ObjStateMap)) continue;   // copied by its own CowCopy (StateCopy.Build); ObjState is a root
            if (StateCopy.IsImmutableType(t) || !seen.Add(t)) continue;
            if (t == typeof(object)) continue;
            if (IsCollection(t, out _, out var args)) { foreach (var a in args) Enqueue(a); continue; }
            if (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(Nullable<>)) { Enqueue(t.GetGenericArguments()[0]); continue; }
            foreach (var f in Mutable(t)) Enqueue(f.FieldType);
        }
        seen.Remove(typeof(object));
        return seen.OrderBy(Name, StringComparer.Ordinal).ToList();

        void Enqueue(Type x)
        {
            if (StateCopy.IsImmutableType(x)) return;
            queue.Enqueue(x);
            if (!x.IsValueType && !x.IsSealed && !x.IsArray && x != typeof(object))
                foreach (var i in Implementations(x)) queue.Enqueue(i);
        }
    }

    /// <summary>Types the generated code can name and copy (accessible from H5.Adventure, no generic owner).</summary>
    public static bool Nameable(Type t)
    {
        if (t.IsGenericType && t.GetGenericTypeDefinition() == typeof(Nullable<>)) return false;
        if (IsCollection(t, out _, out var args)) return args.All(Visible);
        if (t.IsGenericType || t.IsAbstract || t.IsInterface || t.Namespace?.StartsWith("System", StringComparison.Ordinal) == true) return false;
        if (!Visible(t)) return false;
        // Every copied field's declaring type must be nameable for its accessor.
        return Mutable(t).All(f => f.DeclaringType == t || (!f.DeclaringType!.IsGenericType && Visible(f.DeclaringType)));
    }

    static bool Visible(Type t)
    {
        if (t.IsArray) return Visible(t.GetElementType()!);
        if (t.IsGenericType && t.GetGenericArguments().Any(a => !Visible(a))) return false;
        if (t.IsVisible) return true;
        if (t.Assembly != typeof(StateCopy).Assembly) return false;
        for (var x = t; x != null; x = x.DeclaringType)
            if (x.IsNestedPrivate || x.IsNestedFamily || x.IsNestedFamANDAssem) return false;
        return true;
    }

    public static string Name(Type t)
    {
        if (t.IsArray) return Name(t.GetElementType()!) + "[]";
        if (t == typeof(int)) return "int";
        if (t == typeof(bool)) return "bool";
        if (t == typeof(string)) return "string";
        if (t == typeof(object)) return "object";
        if (t.IsGenericType)
        {
            if (t.GetGenericTypeDefinition() == typeof(Nullable<>)) return Name(t.GetGenericArguments()[0]) + "?";
            var n = t.GetGenericTypeDefinition().FullName!;
            n = n[..n.IndexOf('`')].Replace('+', '.');
            return "global::" + n + "<" + string.Join(", ", t.GetGenericArguments().Select(Name)) + ">";
        }
        return "global::" + t.FullName!.Replace('+', '.');
    }

    static string Ident(Type t)
    {
        var sb = new StringBuilder();
        foreach (char c in Name(t).Replace("global::", "")) sb.Append(char.IsLetterOrDigit(c) ? c : '_');
        return sb.ToString();
    }

    public static string Generate()
    {
        var types = Reached().Where(Nameable).ToList();
        var gen = new HashSet<Type>(types);
        var sb = new StringBuilder();
        sb.Append("// <auto-generated> by tests/H5.Adventure.Tests/StateCopyGeneratedTests.cs (StateCopyGenerator): run that test with\n");
        sb.Append("// H5_REGEN_STATECOPY=1 after changing a state type. Do not edit by hand. </auto-generated>\n");
        sb.Append("#nullable disable\n");
        sb.Append("using System.Runtime.CompilerServices;\n\n");
        sb.Append("namespace H5.Adventure.AI;\n\n");
        sb.Append("public static partial class StateCopy\n{\n");
        sb.Append("    static Dictionary<Type, Func<object, object>> GeneratedCopiers() => new()\n    {\n");
        foreach (var t in types)
        {
            string fn = IsCollection(t, out var m, out var args) ? $"{m}<{string.Join(", ", args.Select(Name))}>"
                : t.IsValueType ? $"static o => (object)S_{Ident(t)}(({Name(t)})o)" : $"static o => C_{Ident(t)}(({Name(t)})o)";
            sb.Append($"        [typeof({Name(t)})] = {fn},\n");
        }
        sb.Append("    };\n\n");
        sb.Append("    static object WithoutObjectsGenerated(object o) => C_H5_Adventure_State_AdvState((global::H5.Adventure.State.AdvState)o, true);\n");

        foreach (var t in types)
        {
            if (IsCollection(t, out _, out _)) continue;
            string tn = Name(t), id = Ident(t);
            bool root = t == typeof(AdvState);
            sb.Append('\n');
            if (t.IsValueType) sb.Append($"    static {tn} S_{id}({tn} s)\n    {{\n        var d = s;\n");
            else
            {
                sb.Append($"    static {tn} C_{id}({tn} s{(root ? ", bool shareObjects = false" : "")})\n    {{\n");
                sb.Append($"        var d = ({tn})Memberwise(s);\n");
            }
            string self = t.IsValueType ? "ref " : "";
            foreach (var f in Mutable(t))
            {
                var ft = f.FieldType;
                string acc = $"F_{id}_{Sanitize(f.Name)}";
                string get = $"{acc}({self}s)", set = $"{acc}({self}d)";
                string ftn = Name(ft);
                string expr;
                if (IsCollection(ft, out var cm, out var ca) && gen.Contains(ft))
                    expr = $"{get} is {{ }} v{Sanitize(f.Name)} ? (v{Sanitize(f.Name)}.GetType() == typeof({ftn}) ? ({ftn}){cm}<{string.Join(", ", ca.Select(Name))}>(v{Sanitize(f.Name)}) : ({ftn})Copy(v{Sanitize(f.Name)})) : null";
                else if (ft.IsValueType && gen.Contains(ft))
                    expr = $"S_{Ident(ft)}({get})";
                else if (!ft.IsValueType && ft.IsSealed && gen.Contains(ft))
                    expr = $"{get} is {{ }} v{Sanitize(f.Name)} ? C_{Ident(ft)}(v{Sanitize(f.Name)}) : null";
                else
                    expr = $"({ftn})Copy({get})";
                if (root && f.Name == nameof(AdvState.Objects))
                    sb.Append($"        if (!shareObjects) {set} = {expr};\n");
                else
                    sb.Append($"        {set} = {expr};\n");
            }
            sb.Append("        return d;\n    }\n");
            foreach (var f in Mutable(t))
            {
                string owner = Name(f.DeclaringType!);
                sb.Append($"    [UnsafeAccessor(UnsafeAccessorKind.Field, Name = \"{f.Name}\")] static extern ref {Name(f.FieldType)} F_{id}_{Sanitize(f.Name)}({(t.IsValueType ? "ref " : "")}{owner} o);\n");
            }
        }
        sb.Append("}\n");
        return sb.ToString();
    }

    static string Sanitize(string n)
    {
        var sb = new StringBuilder();
        foreach (char c in n) sb.Append(char.IsLetterOrDigit(c) ? c : '_');
        return sb.ToString();
    }
}
