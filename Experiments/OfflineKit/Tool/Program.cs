// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Give.Offline;
using Monad.Compiler;
using Monad.Library;

return Session.Launch(() => Command.Execute(args));

internal static class Command
{
    private const string Help =
#if GIVE_SDK
        """
        Give checkout compiler
          give plan --duplex PROGRAM.gv
          give compile --target cil|aot|wasm --duplex [--allow-get NAME] PROGRAM.gv NEW_DIRECTORY
          give compile-plan --target cil|aot|wasm --duplex [--allow-get NAME] PLAN.json NEW_DIRECTORY
        The experimental duplex profile requires a .NET SDK for CIL and AOT.
        """ + "\n" +
#else
        "Give for Apple silicon\n" +
#endif
        """
        In an empty folder, start with give new .
          give new DIRECTORY
          give compile --target cil|aot|wasm|cil,wasm [LIBRARIES...] PROGRAM.gv NEW_DIRECTORY
          give compile-plan --target cil|aot|wasm|cil,wasm PLAN.json NEW_DIRECTORY
        Add --wasi after --target wasm for a standalone Console command.
        Select cil,wasm for the numeric DLL and WebAssembly export together.
          give check FILE.gv
          give run FILE.gv [INTEGER|-]
          give test FILE.gv
          give build FILE.gv NEW_DIRECTORY   (package a checked player)
          give check LIBRARIES... PROGRAM.gv
          give test LIBRARIES... PROGRAM.gv
          give run LIBRARIES... PROGRAM.gv [INTEGER|-]
          give build LIBRARIES... PROGRAM.gv NEW_DIRECTORY   (package a checked player)
          give cil FILE.gv NEW.dll   (pure int to int only)
        For Console use --source LIBRARY.gv or --module FILE SHA256 for each library.
        For a numeric caller use one --source LIBRARY.gv.
        Try give run Hello.gv and give run Price.gv 4
        Move the entire built folder, then use ./run inside it.
        """;

    public static int Execute(string[] args)
    {
        if (args is [] or ["--help"] or ["help"])
        {
            Session.Info(Help);
            return 0;
        }
        if (args is ["new", var folder])
        {
            New(folder);
            return 0;
        }
#if GIVE_SDK
        if (args is ["plan", "--duplex", var programFile])
        {
            Console.OpenStandardOutput().Write(Monad.Library.Duplex.DuplexProfile.Plan(programFile));
            return 0;
        }
        if (args is ["compile" or "compile-plan", "--target", var selected, "--duplex", .. var rest])
        {
            if (!ModelCompiler.IsTarget(selected) || rest is not ([_, _] or ["--allow-get", _, _, _]))
                return Usage();
            Give.Offline.Compilation.WriteDuplex(selected, args[0] == "compile", rest[^2], rest[^1],
                rest.Length == 4 ? rest[1] : null);
            return 0;
        }
#endif
        var libraries = new List<string>();
        var pins = new List<(string File, string Pin)>();
        var budget = new GiveBuildBudget();
        string? target = null;
        bool wasi = args is ["compile" or "compile-plan", "--target", "wasm", "--wasi", ..];
        if (wasi) args = [..args[..3], ..args[4..]];
        if (args[0] == "compile-plan")
        {
            if (args is not [_, "--target", var selection, var planFile, var outputDirectory] ||
                !ModelCompiler.IsTarget(selection)) return Usage();
            Give.Offline.Compilation.Write(selection, ModelCompiler.Read(planFile), outputDirectory, wasi);
            return 0;
        }
        if (args[0] == "compile")
        {
            if (args is not [_, "--target", _, _, _, ..] || !ModelCompiler.IsTarget(args[2])) return Usage();
            target = args[2];
        }
        int first = target == null ? 1 : 3, next = first;
        while (next < args.Length && args[next] is "--source" or "--module")
        {
            if (libraries.Count + pins.Count >= budget.Units - 1)
                throw new InvalidDataException($"Supply at most {budget.Units - 1} dependencies.");
            if (args[next] == "--source" && next + 2 < args.Length)
            {
                libraries.Add(args[next + 1]);
                next += 2;
            }
            else if (args[next] == "--module" && next + 3 < args.Length)
            {
                pins.Add((args[next + 1], args[next + 2]));
                next += 3;
            }
            else return Usage();
        }
        if (next >= args.Length) return Usage();
        bool linked = next > first;
        string source = args[next];
        string[] tail = args[(next + 1)..];
        bool valid = args[0] switch
        {
            "check" or "test" => tail.Length == 0,
            "run" => tail.Length <= 1,
            "compile" or "build" or "prepare-image" or "prepare-player" => tail.Length == 1,
            "cil" => !linked && tail.Length == 1,
            _ => false
        };
        if (!valid) return Usage();
        if (target != null && !linked)
        {
            var snapshot = GiveProject.IsSourcePath(source) && !Path.Exists(source + ".json")
                ? new GiveProject("give", GiveProject.LoadStandalone(source)) : GiveProject.Load(source);
            var analysis = snapshot.Analyze();
            foreach (var issue in analysis.Diagnostics) Session.Error(snapshot.Tree.SourceText.Format(issue));
            if (!analysis.Diagnostics.IsEmpty) return 1;
            Give.Offline.Compilation.Write(target, Monad.Library.Program.PlanBytes(analysis), tail[0], wasi);
            return 0;
        }
        if (!source.EndsWith(".gv", StringComparison.Ordinal))
            throw new InvalidDataException("Choose a .gv source file.");
        GiveAnalysis? result = Analyze(source, libraries, pins, budget);
        if (result == null) return 1;
        if (target != null)
        {
            Give.Offline.Compilation.Write(target, Monad.Library.Program.PlanBytes(result), tail[0], wasi);
            return 0;
        }
        byte[] plan = result.Entries?.Write() ?? (result.Scalar is { } scalar
            ? Encoding.UTF8.GetBytes(scalar.Write())
            : throw new InvalidDataException(Session.Signatures));
        var program = new Session(plan);
        switch (args[0])
        {
            case "run": return program.Run(tail);
            case "test": Cases.Run(program, source + ".tests.json"); break;
            case "prepare-image" when result.Entries is { } entry:
                var executable = Cil.EmitConsole(entry);
                using (var file = File.Open(Path.Combine(tail[0], "GiveConsole.dll"), FileMode.CreateNew, FileAccess.Write))
                    file.Write(executable);
                File.Copy(typeof(Monad.Runtime.ConsoleProgram).Assembly.Location, Path.Combine(tail[0], "Monad.Runtime.dll"));
                break;
            case "prepare-player":
                if (result.Entries is not { Library: null, RecordResults.Count: 0 })
                    throw new InvalidDataException("Use a closed Console program for this target.");
                using (var output = File.Open(Path.Combine(tail[0], "program.json"), FileMode.CreateNew, FileAccess.Write))
                    output.Write(plan);
                break;
            case "prepare-image":
            case "cil":
                if (result.Scalar is not { Input: "int", Output: "int" } numeric)
                    throw new InvalidDataException("Use a pure int main(int n) for this CIL target.");
                var image = Cil.EmitNumeric(numeric);
                string assembly = args[0] == "cil" ? tail[0] : Path.Combine(tail[0], "GiveNumeric.dll");
                using (var output = File.Open(assembly, FileMode.CreateNew, FileAccess.Write)) output.Write(image);
                Session.Info($"Wrote {assembly} (Give.Generated.Numeric.Run)");
                break;
            case "build": Build(plan, tail[0]); break;
            default: Session.Info($"PASS {source}");
                break;
        }
        return 0;
    }

    private static int Usage()
    {
        Session.Error(Help);
        return 2;
    }

    private static GiveAnalysis? Analyze(string source, List<string> libraries,
        List<(string File, string Pin)> pins, GiveBuildBudget budget)
    {
        var paths = new HashSet<string>(StringComparer.Ordinal) { Path.GetFullPath(source) };
        foreach (string path in libraries.Concat(pins.Select(p => p.File)))
            if (!paths.Add(Path.GetFullPath(path)))
                throw new InvalidDataException("Choose different library and caller files.");

        bool linked = paths.Count != 1;
        var tree = linked
            ? SyntaxTree.ParseGiveText(ReplayFiles.Saved(source, true, out _, out _, "Caller"))
            : GiveProject.LoadStandalone(source);
        GiveModule? module = null;
        GiveAnalysis result;
        if (!linked)
            result = new GiveProject("give", tree).Analyze();
        else if (tree.ImportsConsole)
        {
            // Bind exactly these snapshots. A library imported through a second
            // library belongs to the project even if main never calls it directly.
            var helpers = new List<SourceText>(libraries.Count);
            int bytes = GiveProject.SourceByteCount(tree.SourceText);
            foreach (string path in libraries)
            {
                var helper = ReplayFiles.Saved(path, false, out _, out _, "Library");
                if ((bytes += GiveProject.SourceByteCount(helper)) > budget.SourceBytes)
                    throw new InvalidDataException("Console sources exceed the Give package size limit.");
                helpers.Add(helper);
            }
            var modules = GiveModule.ReadMany(GiveTextMode.Inline, pins.Select(p =>
                ((ReadOnlyMemory<byte>)ReplayFiles.ReadSnapshot(p.File, GiveModule.MaxBytes), p.Pin)), budget.Constants);
            var package = GivePackage.BindConsole(tree.SourceText, [.. helpers], modules, budget);
            if (helpers.Count == 1 && pins.Count == 0 &&
                !package.VisibleFrom(tree.SourceText.Path).Any(item => item.Source.Path == helpers[0].Path))
                throw new InvalidDataException($"Expected {source} to import a public declaration from {libraries[0]}.");
            if (package.UnreferencedNamespacesFrom(tree.SourceText.Path) is [var unused, ..])
                throw new InvalidDataException($"Expected {source} to import '{unused}' directly or through another library.");
            result = new(null, []) { Entries = package.Model };
        }
        else
        {
            if (libraries.Count != 1 || pins.Count != 0)
                throw new InvalidDataException("For this numeric project choose one library with --source.");
            module = GiveModule.Create(ReplayFiles.Saved(libraries[0], false, out _, out _, "Library"));
            result = GiveModule.Link(tree, [module]).Plan();
        }
        foreach (var issue in result.Diagnostics)
            Session.Error(module?.Format(tree, issue) ?? tree.SourceText.Format(issue));
        if (!result.Diagnostics.IsEmpty) return null;
        if (module != null && result.Scalar is not { Input: "int", Output: "int" })
            throw new InvalidDataException("Use a pure int main(int n) with one pure library.");
        return result;
    }

    private static void New(string folder)
    {
        var directory = Directory.CreateDirectory(folder);
        if (directory.Attributes.HasFlag(FileAttributes.ReparsePoint) || directory.EnumerateFileSystemInfos().Any(
                item => item.Name != ".DS_Store" || item is not FileInfo || item.Attributes.HasFlag(FileAttributes.ReparsePoint)))
            throw new InvalidDataException("Choose an empty folder or a new folder name.");
        var assembly = Assembly.GetExecutingAssembly();
        foreach (string file in new[] { "Hello.gv", "Price.gv" })
        {
            foreach (string name in new[] { file, file + ".tests.json" })
            {
                using var template = assembly.GetManifestResourceStream("Starter." + name)
                    ?? throw new InvalidDataException("Missing starter file.");
                using var output = File.Open(Path.Combine(folder, name), FileMode.CreateNew, FileAccess.Write);
                template.CopyTo(output);
            }
            using var project = File.Open(Path.Combine(folder, file + ".json"), FileMode.CreateNew, FileAccess.Write);
            JsonSerializer.Serialize(project, new { schema = "give.project.v3", source = file });
        }
        Session.Info($"Created Hello.gv and Price.gv with saved tests in {folder}");
    }

    // No invocation of the SDK or a compiler executable. Copy only the published
    // player inventory, not the current directory or the compiler's dependencies.
    private static void Build(byte[] plan, string name)
    {
        string target = Path.TrimEndingDirectorySeparator(Path.GetFullPath(name));
        string? parent = Path.GetDirectoryName(target);
        if (parent == null || !Directory.Exists(parent) || Path.Exists(target))
            throw new InvalidDataException("Choose a new directory inside an existing folder.");
        string stage = Path.Combine(parent, ".give-" + Guid.NewGuid().ToString("N"));
        string lib = Path.Combine(stage, "libexec");
        string kit = AppContext.BaseDirectory;
        Directory.CreateDirectory(stage);
        try
        {
            Directory.CreateDirectory(lib);
            var inventory = File.ReadAllLines(Path.Combine(kit, "player.sha256"));
            if (inventory.Length is < 1 or > 512) throw new InvalidDataException("Invalid player inventory.");
            foreach (string line in inventory)
            {
                if (line.Length <= 66 || line[64..66] != "  " || line[66..] != Path.GetFileName(line[66..]) ||
                    line[66..] is "." or "..")
                    throw new InvalidDataException("Invalid player file name.");
                string file = line[66..];
                string copy = Path.Combine(lib, file);
                string path = Path.Combine(kit, file);
                if (File.GetAttributes(path).HasFlag(FileAttributes.ReparsePoint))
                    throw new InvalidDataException($"Unexpected link in player: {file}");
                File.Copy(path, copy);
                using var stream = File.OpenRead(copy);
                if (!Convert.ToHexStringLower(SHA256.HashData(stream)).Equals(line[..64], StringComparison.Ordinal))
                    throw new InvalidDataException($"Damaged player file: {file}");
            }
            if (!File.Exists(Path.Combine(lib, "run"))) throw new InvalidDataException("Missing player executable.");
            File.WriteAllBytes(Path.Combine(lib, "program.json"), plan);
            File.CreateSymbolicLink(Path.Combine(stage, "run"), "libexec/run");
            Directory.Move(stage, target);
        }
        finally
        {
            if (Directory.Exists(stage)) Directory.Delete(stage, recursive: true);
        }
        Session.Info($"Built {target}. Move the whole folder and launch ./run inside it.");
    }
}
