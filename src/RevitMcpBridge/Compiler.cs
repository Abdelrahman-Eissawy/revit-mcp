// Turns the C# text Claude sends into a method that runs inside Revit.
// Revit 2025+ (.NET 8/10): Roslyn, modern C#.   Revit 2019-2024 (.NET Framework): the built-in compiler, C# 5.
using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Reflection;
#if NET48
using System.CodeDom.Compiler;
using Microsoft.CSharp;
#else
using Microsoft.CodeAnalysis;
using Microsoft.CodeAnalysis.CSharp;
#endif

namespace RevitMcpBridge
{
    public static class Compiler
    {
#if NET48
        public const string Language = "C# 5 (Revit 2024 and older): no ?. operator, no $\"\" strings, no => members, no 'out var', no pattern matching";
#else
        public const string Language = "modern C#";
#endif
        static readonly Dictionary<string, MethodInfo> _cache = new Dictionary<string, MethodInfo>();

        // Helpers every script can call. Written in C# 5 so they compile on every Revit.
        const string Helpers = @"
public static string S(Dictionary<string,object> a,string k,string d=null){return a!=null&&a.ContainsKey(k)&&a[k]!=null?a[k].ToString():d;}
public static double D(Dictionary<string,object> a,string k,double d=0){return a!=null&&a.ContainsKey(k)&&a[k]!=null?Convert.ToDouble(a[k]):d;}
public static long I(Dictionary<string,object> a,string k,long d=0){return a!=null&&a.ContainsKey(k)&&a[k]!=null?Convert.ToInt64(a[k]):d;}
public static bool B(Dictionary<string,object> a,string k,bool d=false){return a!=null&&a.ContainsKey(k)&&a[k]!=null?Convert.ToBoolean(a[k]):d;}
public static List<object> L(Dictionary<string,object> a,string k){return a!=null&&a.ContainsKey(k)?a[k] as List<object>:null;}
public static string Pv(Element e,string n){var p=e.LookupParameter(n);if(p==null||!p.HasValue){var t=e.Document.GetElement(e.GetTypeId());p=t==null?null:t.LookupParameter(n);}return p==null?null:(p.StorageType==StorageType.String?p.AsString():p.AsValueString());}
public class QuietFailures : IFailuresPreprocessor { public List<string> Messages = new List<string>();
  public FailureProcessingResult PreprocessFailures(FailuresAccessor fa){ bool err=false;
    foreach (var f in fa.GetFailureMessages()){ Messages.Add(f.GetSeverity()+"": ""+f.GetDescriptionText()); if (f.GetSeverity()==FailureSeverity.Warning) fa.DeleteWarning(f); else err=true; }
    return err ? FailureProcessingResult.ProceedWithRollBack : FailureProcessingResult.Continue; } }
public static QuietFailures Quiet(Transaction t){ var q=new QuietFailures(); var o=t.GetFailureHandlingOptions(); o.SetFailuresPreprocessor(q); o.SetClearAfterRollback(true); t.SetFailureHandlingOptions(o); return q; }
";

        static bool Wanted(string n)
        {
            return n.StartsWith("System") || n == "mscorlib" || n == "netstandard" || n.StartsWith("RevitAPI") || n == "Microsoft.CSharp";
        }

        public static MethodInfo Compile(string code, string members, string[] usings)
        {
            var us = new List<string> { "System", "System.Collections", "System.Collections.Generic", "System.Linq", "System.Text", "System.IO",
                "Autodesk.Revit.DB", "Autodesk.Revit.UI", "Autodesk.Revit.ApplicationServices", "Autodesk.Revit.DB.Architecture", "Autodesk.Revit.DB.Structure" };
            if (usings != null) us.AddRange(usings.Where(x => !string.IsNullOrWhiteSpace(x)));
            us = us.Distinct().ToList();
            var head = string.Join("\n", us.Select(x => "using " + x + ";")) + "\nnamespace RevitMcpScript { public static class Script {\n" + Helpers + (members ?? "") +
                "\npublic static object Run(UIApplication uiapp, Document doc, Dictionary<string,object> args, StringBuilder log) {\n";
            var src = head + code + "\n}}}";
            int offset = head.Split('\n').Length - 1;   // lines before the user's first line
            var key = src.GetHashCode() + ":" + src.Length;
            lock (_cache) { if (_cache.TryGetValue(key, out var hit)) return hit; }

            var paths = new List<string>(); var seen = new HashSet<string>();
            foreach (var asm in AppDomain.CurrentDomain.GetAssemblies())
            {
                try
                {
                    if (asm.IsDynamic || string.IsNullOrEmpty(asm.Location)) continue;
                    var n = asm.GetName().Name;
                    if (Wanted(n) && seen.Add(n)) paths.Add(asm.Location);
                }
                catch { }
            }
            Assembly built;
#if NET48
            using (var provider = new CSharpCodeProvider())
            {
                var cp = new CompilerParameters { GenerateInMemory = true, GenerateExecutable = false, TreatWarningsAsErrors = false };
                cp.ReferencedAssemblies.AddRange(paths.ToArray());
                var res = provider.CompileAssemblyFromSource(cp, src);
                var errs = res.Errors.Cast<CompilerError>().Where(e => !e.IsWarning).Take(8).ToList();
                if (errs.Count > 0) throw new Exception("compile: " + string.Join(" | ", errs.Select(e => "line " + (e.Line - offset) + ": " + e.ErrorText)));
                built = res.CompiledAssembly;
            }
#else
            var comp = CSharpCompilation.Create("RevitMcpScript_" + Guid.NewGuid().ToString("N"), new[] { CSharpSyntaxTree.ParseText(src) },
                paths.Select(p => (MetadataReference)MetadataReference.CreateFromFile(p)), new CSharpCompilationOptions(OutputKind.DynamicallyLinkedLibrary));
            using (var ms = new MemoryStream())
            {
                var res = comp.Emit(ms);
                if (!res.Success)
                    throw new Exception("compile: " + string.Join(" | ", res.Diagnostics.Where(d => d.Severity == DiagnosticSeverity.Error).Take(8)
                        .Select(d => "line " + (d.Location.GetLineSpan().StartLinePosition.Line + 1 - offset) + ": " + d.GetMessage())));
                built = Assembly.Load(ms.ToArray());
            }
#endif
            var mi = built.GetType("RevitMcpScript.Script").GetMethod("Run");
            lock (_cache) { _cache[key] = mi; }
            return mi;
        }
    }
}
