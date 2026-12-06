using System;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Runtime.Loader;

static class Program
{
    static string Deps = "";

    static void Main(string[] args)
    {
        string root = AppContext.BaseDirectory;
        Deps = Path.GetFullPath(Path.Combine(root, "..", "..", "..", "..", "src", "ValleyRain", "deps"));
        if (!Directory.Exists(Deps))
            Deps = @"F:\Windows Server core GUI tool\TUI_TOOL\ValleyRain\src\ValleyRain\deps";

        AssemblyLoadContext.Default.Resolving += (ctx, name) =>
        {
            string path = Path.Combine(Deps, name.Name + ".dll");
            return File.Exists(path) ? ctx.LoadFromAssemblyPath(path) : null;
        };

        var asm = AssemblyLoadContext.Default.LoadFromAssemblyPath(Path.Combine(Deps, "Stardew Valley.dll"));
        Console.WriteLine("Loaded: " + asm.FullName);

        foreach (string typeName in args)
        {
            Type t = asm.GetType(typeName, throwOnError: false);
            if (t == null)
            {
                Type[] all;
                try { all = asm.GetTypes(); }
                catch (ReflectionTypeLoadException ex) { all = ex.Types.Where(x => x != null).ToArray()!; }
                t = all.FirstOrDefault(x =>
                    x.Name == typeName ||
                    x.Name.Split('`')[0] == typeName ||
                    x.FullName.EndsWith("." + typeName, StringComparison.Ordinal));
            }
            if (t == null)
            {
                Console.WriteLine($"\n### {typeName}: NOT FOUND");
                continue;
            }

            Console.WriteLine($"\n### {t.FullName}  (base: {t.BaseType?.Name})");
            foreach (var c in t.GetConstructors(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance)
                              .OrderBy(c => c.GetParameters().Length))
            {
                string ps = string.Join(", ", c.GetParameters().Select(p => $"{TypeName(p.ParameterType)} {p.Name}"));
                Console.WriteLine($"  CTOR ({ps})");
            }
            foreach (var p in t.GetProperties(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
                              .OrderBy(p => p.Name))
            {
                Console.WriteLine($"  PROP {TypeName(p.PropertyType)} {p.Name} {{ {(p.CanRead ? "get; " : "")}{(p.CanWrite ? "set; " : "")}}}");
            }
            foreach (var f in t.GetFields(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
                              .OrderBy(f => f.Name))
            {
                string extra = f.IsStatic && f.FieldType == typeof(string) ? $" = \"{f.GetValue(null)}\"" : "";
                string mods = (f.IsPublic ? "public " : f.IsAssembly ? "internal " : "nonpublic ") + (f.IsStatic ? "static " : "");
                Console.WriteLine($"  FIELD {mods}{TypeName(f.FieldType)} {f.Name}{extra}");
            }
            foreach (var m in t.GetMethods(BindingFlags.Public | BindingFlags.NonPublic | BindingFlags.Instance | BindingFlags.Static | BindingFlags.DeclaredOnly)
                              .Where(m => !m.IsSpecialName)
                              .OrderBy(m => m.Name))
            {
                string ps = string.Join(", ", m.GetParameters().Select(p => $"{TypeName(p.ParameterType)} {p.Name}"));
                Console.WriteLine($"  METHOD {TypeName(m.ReturnType)} {m.Name}({ps})");
            }
        }
    }

    static string TypeName(Type t)
    {
        if (t.IsGenericType)
            return t.Name.Split('`')[0] + "<" + string.Join(", ", t.GetGenericArguments().Select(TypeName)) + ">";
        return t.Name;
    }
}
