using System.Diagnostics;
using System.Globalization;
using System.Text.Json;
using BlazorNative.Browser.JavaScript;
using BlazorNative.Browser.JavaScript.Compiler;

namespace JsBench;

/// <summary>One benchmark in this process: a fresh realm with <c>console.log</c>, <c>print</c> and <c>performance.now</c>,
/// the file compiled and run, its BENCH line passed on and a COMPILE line with the compiler's statistics added.</summary>
static class Host
{
    public static int RunOne(string file, bool lazy)
    {
        var realm = new Realm();
        ScriptCompiler.Install(realm);
        var clock = Stopwatch.StartNew();
        NativeCall log = (_, a) =>
        {
            Console.WriteLine(string.Join(" ", a.ToArray().Select(Conversions.ToString)));
            return JsValue.Undefined;
        };
        var console = realm.NewObject();
        realm.Method(console, "log", 1, log);
        realm.GlobalObject.FastSet("console", console);
        realm.Method(realm.GlobalObject, "print", 1, log);
        var performance = realm.NewObject();
        realm.Method(performance, "now", 0, (_, _) => clock.Elapsed.TotalMilliseconds);
        realm.GlobalObject.FastSet("performance", performance);

        string source = File.ReadAllText(file);
        long jitBefore = (long)System.Runtime.JitInfo.GetCompilationTime().TotalMicroseconds;
        CompiledScript script;
        try
        {
            script = ScriptCompiler.Compile(realm, source, new CompileOptions { Lazy = lazy, SourceName = Path.GetFileName(file) });
            script.Run();
            (realm.Jobs as MicrotaskQueue)?.RunJobs();
        }
        catch (JsException e)
        {
            Console.Error.WriteLine("failed: " + e.Message);
            return 1;
        }
        var s = script.Statistics;
        var compile = new Dictionary<string, object>
        {
            ["functionsCompiled"] = s.FunctionsCompiled,
            ["functionsSeen"] = s.FunctionsSeen,
            ["compilerMs"] = Math.Round(s.CompilerMs, 3),
            ["preParseMs"] = Math.Round(s.PreParseMs, 3),
            ["parseMs"] = Math.Round(s.ParseMs, 3),
            ["analyzeMs"] = Math.Round(s.AnalyzeMs, 3),
            ["emitMs"] = Math.Round(s.EmitMs, 3),
            ["ilBytes"] = s.IlBytes,
            ["largestMethodIl"] = s.LargestMethodIl,
            ["jitMs"] = Math.Round(((long)System.Runtime.JitInfo.GetCompilationTime().TotalMicroseconds - jitBefore) / 1000.0, 3),
        };
        Console.WriteLine("COMPILE " + JsonSerializer.Serialize(compile));
        if (Op.Stats)
            foreach (var (what, count) in Op.SlowCounts.OrderByDescending(p => p.Value).Take(25))
                Console.Error.WriteLine($"slow {count,12} {what}");
        return 0;
    }

    /// <summary>
    /// The compiler's own cost per function (Browser-Plan §5: at most 0.1 ms): every function of each file compiled
    /// without running (no JIT), once cold (the first files in the process pay the JIT of the compiler itself) and then
    /// warm, the median of <paramref name="runs"/> warm passes.
    /// </summary>
    public static int CompileCost(IEnumerable<string> files, int runs)
    {
        var options = new CompileOptions { Lazy = true };
        Console.WriteLine("| File | Functions | Unsupported | Cold ms | Warm ms | Warm µs/fn | Parse | Analysis | Emission |");
        Console.WriteLine("|---|---:|---:|---:|---:|---:|---:|---:|---:|");
        int totalFunctions = 0;
        double totalWarm = 0;
        foreach (string file in files)
        {
            string source = File.ReadAllText(file);
            var cold = ScriptCompiler.CompileEverything(new Realm(), source, options, out int unsupported);
            var warm = Enumerable.Range(0, runs).Select(_ => ScriptCompiler.CompileEverything(new Realm(), source, options, out _))
                .OrderBy(s => s.CompilerMs).ElementAt(runs / 2);
            totalFunctions += warm.FunctionsCompiled;
            totalWarm += warm.CompilerMs;
            Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
                $"| {Path.GetFileNameWithoutExtension(file)} | {warm.FunctionsCompiled} | {unsupported} | {cold.CompilerMs:F1} | {warm.CompilerMs:F2} | {1000 * warm.MsPerFunction:F1} | {warm.PreParseMs + warm.ParseMs:F2} | {warm.AnalyzeMs:F2} | {warm.EmitMs:F2} |"));
        }
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture, $"COMPILECOST {{\"functions\":{totalFunctions},\"warmMs\":{totalWarm:F2},\"usPerFunction\":{1000 * totalWarm / totalFunctions:F1}}}"));
        return 0;
    }

    /// <summary>The lazy pre-parse alone on a large script, warm: the tokenizer pass plus the parse of the top level's
    /// skeleton, as MB/s of source (Browser-Plan §4.1, step 1: at least 50 MB/s on SP0's TypeScript bundle).</summary>
    public static int PreParse(string file, int runs)
    {
        string source = File.ReadAllText(file);
        var results = new List<(double PreParse, double Parse, double Total)>();
        for (int i = 0; i < runs + 2; i++)
        {
            var (scan, parse, _) = ScriptCompiler.PreParse(source);
            if (i >= 2)
                results.Add((scan, parse, scan + parse));
        }
        var eager = new List<double>();
        for (int i = 0; i < 3; i++)
        {
            var t = Stopwatch.StartNew();
            new Acornima.Parser(new Acornima.ParserOptions { EcmaVersion = Acornima.EcmaVersion.Latest }).ParseScript(source);
            eager.Add(t.Elapsed.TotalMilliseconds);
        }
        double mb = source.Length / 1e6;
        var median = results.OrderBy(r => r.Total).ElementAt(results.Count / 2);
        Console.WriteLine(string.Create(CultureInfo.InvariantCulture,
            $"PREPARSE {{\"file\":\"{Path.GetFileName(file)}\",\"mchars\":{mb:F2},\"preParseMs\":{median.PreParse:F1},\"skeletonParseMs\":{median.Parse:F1},\"totalMs\":{median.Total:F1},\"mbPerS\":{mb / (median.Total / 1000):F1},\"fullParseMs\":{eager.Min():F1}}}"));
        return 0;
    }
}
