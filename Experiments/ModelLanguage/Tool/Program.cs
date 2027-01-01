// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;
using Monad.ModelLanguage;

if (args is not ["numeric" or "owned" or "linked" or "text" or "format" or "views" or "loops" or "blocks" or "records" or "primitives" or "characters" or "recovery" or "bytes" or "lines" or "columns" or "ranges" or "lengths" or "folds" or "starts", var input, var output])
{
    Console.Error.WriteLine("Usage: give model numeric|owned|linked|text|format|views|loops|blocks|records|primitives|characters|recovery|bytes|lines|columns|ranges|lengths|folds|starts INPUT NEW_OUTPUT (.json, .gasm or .gmb)");
    return 2;
}

try
{
    var profile = args[0] switch
    {
        "numeric" => ModelProfile.CheckedEntries,
        "owned" => ModelProfile.OwnedEntries,
        "linked" => ModelProfile.LinkedEntries,
        "text" => ModelProfile.TextEntries,
        "format" => ModelProfile.FormatEntries,
        "views" => ModelProfile.ViewEntries,
        "loops" => ModelProfile.LoopEntries,
        "blocks" => ModelProfile.BlockEntries,
        "records" => ModelProfile.RecordEntries,
        "primitives" => ModelProfile.PrimitiveEntries,
        "characters" => ModelProfile.CharacterEntries,
        "recovery" => ModelProfile.RecoveryEntries,
        "bytes" => ModelProfile.ByteEntries,
        "lines" => ModelProfile.LineEntries,
        "columns" => ModelProfile.ColumnEntries,
        "ranges" => ModelProfile.RangeEntries,
        "lengths" => ModelProfile.LengthEntries,
        "folds" => ModelProfile.FoldEntries,
        _ => ModelProfile.StartEntries
    };
    string source = Extension(input), target = Extension(output);
    byte[] bytes;
    using (var stream = File.OpenRead(input))
    {
        if (stream.Length > CheckedModel.MaxBytes) throw new InvalidDataException("Model exceeds the host byte array capacity.");
        bytes = new byte[stream.Length];
        stream.ReadExactly(bytes);
        if (stream.ReadByte() != -1) throw new InvalidDataException("Model changed while reading.");
    }

    var model = Read(source, bytes, profile);
    var package = model.Package.Write();
    var encoded = target switch
    {
        ".gasm" => ModelText.Write(model),
        ".gmb" => CompactModel.Write(model),
        _ => package
    };
    // Any accepted conversion must preserve the existing checked package,
    // including private definitions, dormant operands and completion roots.
    if (!Read(target, encoded, profile).Package.Write().AsSpan().SequenceEqual(package))
        throw new InvalidDataException("Conversion changed the checked package.");
    WriteNew(Path.GetFullPath(output), encoded);
    return 0;
}
catch (Exception error) when (error is IOException or InvalidDataException or UnauthorizedAccessException)
{
    Console.Error.WriteLine("give model: " + error.Message);
    return 1;
}

static string Extension(string path) => Path.GetExtension(path) switch
{
    ".gasm" or ".gmb" or ".json" => Path.GetExtension(path),
    _ => throw new InvalidDataException("Expected .json (entry package), .gasm (text) or .gmb (compact).")
};

static CheckedModel Read(string extension, byte[] data, ModelProfile profile) => extension switch
{
    ".gasm" => ModelText.Read(data, profile),
    ".gmb" => CompactModel.Read(data, profile),
    _ => new(EntryPackage.Read(data), profile)
};

static void WriteNew(string destination, byte[] data)
{
    if (Path.Exists(destination) || new FileInfo(destination).LinkTarget != null)
        throw new IOException("Choose a new output path. The destination already exists.");
    // Two conversions can pass the friendly check above concurrently.
    // CreateNew claims this exact name exclusively, after all verification.
    var stream = new FileStream(destination, FileMode.CreateNew, FileAccess.Write, FileShare.None);
    try
    {
        using (stream) stream.Write(data);
    }
    catch
    {
        File.Delete(destination);
        throw;
    }
}
