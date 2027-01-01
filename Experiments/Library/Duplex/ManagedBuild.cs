// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Security.Cryptography;

namespace Monad.Library.Duplex;

// The managed and native builds compile identical, deterministic program
// assemblies. The AOT link uses that assembly as an ordinary IL reference.
internal static class ManagedBuild
{
    internal static (string File, string? Rid, string CilHash) Write(Lowered program, string target, string staging)
    {
        string generated = ManagedEmitter.Generate(program);
        var work = Directory.CreateTempSubdirectory("give-pending-");
        try
        {
            var managed = work.CreateSubdirectory("managed").FullName;
            using var template = new StreamReader(typeof(ManagedBuild).Assembly.GetManifestResourceStream("ManagedHost")!);
            File.WriteAllText(Path.Combine(managed, "Host.cs"), template.ReadToEnd());
            File.WriteAllText(Path.Combine(managed, "Program.cs"), generated);
            File.WriteAllText(Path.Combine(managed, "GiveProgram.csproj"), Project(false));
            string cil = Path.Combine(managed, "out");
            Sdk(managed, "build", "-o", cil);
            string dll = Path.Combine(cil, "GiveProgram.dll");
            string cilHash = Hash(dll);
            string? rid = null;
            string file;
            if (target == "cil")
            {
                file = "GiveProgram.dll";
                foreach (string path in Directory.GetFiles(cil))
                    File.Copy(path, Path.Combine(staging, Path.GetFileName(path)));
            }
            else
            {
                rid = RuntimeInformation.RuntimeIdentifier;
                var native = work.CreateSubdirectory("native").FullName;
                File.WriteAllText(Path.Combine(native, "GiveApp.csproj"), Project(true));
                File.WriteAllText(Path.Combine(native, "Launch.cs"), "return await Give.Generated.Application.Main(args);");
                Sdk(native, "publish", "-r", rid, "-o", "out");
                file = OperatingSystem.IsWindows() ? "GiveApp.exe" : "GiveApp";
                File.Copy(Path.Combine(native, "out", file), Path.Combine(staging, file));
            }
            return (file, rid, cilHash);
        }
        finally
        {
            work.Delete(recursive: true);
        }
    }

    private static string Hash(string path) => Convert.ToHexStringLower(SHA256.HashData(File.ReadAllBytes(path)));

    private static string Project(bool native) => $$"""
        <Project Sdk="Microsoft.NET.Sdk">
          <PropertyGroup>
            <TargetFramework>net10.0</TargetFramework>
            <OutputType>Exe</OutputType>
            <ImplicitUsings>enable</ImplicitUsings>
            <DebugType>none</DebugType>
            <Deterministic>true</Deterministic>
            <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
            <InvariantGlobalization>true</InvariantGlobalization>
            <UseAppHost>{{(native ? "true" : "false")}}</UseAppHost>
          </PropertyGroup>
          {{(native ? """
          <PropertyGroup><PublishAot>true</PublishAot></PropertyGroup>
          <ItemGroup>
            <Reference Include="GiveProgram"><HintPath>../managed/out/GiveProgram.dll</HintPath></Reference>
          </ItemGroup>
          """ : "")}}
        </Project>
        """;

    private static void Sdk(string cwd, params string[] arguments)
    {
        string dotnet = Environment.GetEnvironmentVariable("DOTNET_HOST_PATH") ?? "dotnet";
        var start = new ProcessStartInfo(dotnet) { WorkingDirectory = cwd, UseShellExecute = false, CreateNoWindow = true };
        foreach (var arg in arguments.Concat(["-c", "Release", "--nologo", "-v:q"]))
            start.ArgumentList.Add(arg);
        // The Windows native tools probe runs through cmd, which drops
        // oversized environment variables. Keep this change process-local.
        if (OperatingSystem.IsWindows() && start.Environment["PATH"] is { Length: > 7500 } path)
        {
            var parts = path.Split(Path.PathSeparator);
            string? sdk = parts.FirstOrDefault(p => File.Exists(Path.Combine(p, "dotnet.exe")));
            if (sdk != null)
                start.Environment["PATH"] = string.Join(Path.PathSeparator, Environment.SystemDirectory,
                    Environment.GetFolderPath(Environment.SpecialFolder.Windows), sdk,
                    Path.Combine(Environment.SystemDirectory, "WindowsPowerShell", "v1.0"));
        }
        try
        {
            using var process = Process.Start(start) ?? throw new IOException("Could not start the .NET SDK.");
            process.WaitForExit();
            if (process.ExitCode != 0)
                throw new InvalidDataException($"SDK {arguments[0]} failed with exit code {process.ExitCode}.");
        }
        catch (System.ComponentModel.Win32Exception error)
        {
            throw new InvalidDataException("The duplex managed targets require a .NET SDK.", error);
        }
    }
}
