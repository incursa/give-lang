// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Globalization;
using System.Text;
using Monad.Computation;
using Monad.MapExecution;

namespace Monad.Compiler;

public static partial class DataCompiler
{
    private sealed partial class Analysis
    {
        private int foldedLiteralBytes;
        public bool UsesBytesOrCharConcat { get; private set; }
        public bool UsesExtendedText { get; private set; }
        // A surface token such as '+', '..' or 'foreach' by itself is
        // insufficient to select a source format. Use the resolved types.
        public bool HasExtendedBinding => UsesExtendedText || UsesArrayIteration || UsesIndependentLengths ||
            UsesRecordRequire || usesSerialCallResults || usesBuildFold;
        private bool usesBuildFold;
        private bool UsesRecordRequire { get; set; }

        // Called after dependency validation and before measuring callers.
        private void FoldConstant(Definition fn)
        {
            var span = fn.Syntax.ReturnExpression!.Span;
            var graph = ExpandEntry(fn);
            bool usesText = graph.Nodes.Any(n => n.Kind == TextKind.Text);
            bool usesBytes = graph.Nodes.Any(n => n.Kind is TextKind.Bytes or TextKind.View);
            UsesBytesOrCharConcat |= usesBytes;
            if (usesBytes && (!unified || OriginalLayout))
            {
                Error("GV2079", span, "Byte constants require current Give lowering. Remove --legacy-text or --rebuild-original.");
                return;
            }
            if (fn.Barrier != null || usesText && textMode != GiveTextMode.Inline || graph.Nodes.Any(n =>
                !Extended(n.Kind) && n.Kind is not (TextKind.Int or TextKind.Long or TextKind.Bool or TextKind.Text or TextKind.Bytes or TextKind.View) ||
                Iteration.IsOperation(n.Op) || n.Op is "Parameter" or "Fold" or "FoldBytes" or "Require" or "Recover" or
                    "ValueOrDefault" or "FailureCode" or "OptionalValue"))
            {
                Error("GV2015", span, "Expected a closed numeric, Boolean, text or byte constant expression without effects.");
                return;
            }

            UsesInlineText |= usesText;
            Constant result;
            try { result = EvaluateConstant(graph, usesText, usesBytes, Build.Meter, Build.Recorder); }
            catch (Exception e) when (FoldFault(e))
            {
                string reason = e is InvalidDataException ? e.Message : e.GetType().Name;
                Error("GV2015", span, $"Invalid constant '{fn.Syntax.Name.Text}' ({reason}).");
                return;
            }

            Freeze(fn, result);
        }
    }

    private static bool FoldFault(Exception e) =>
        e is ArithmeticException or InvalidDataException or ArgumentOutOfRangeException or FormatException or DecoderFallbackException;

    // Both named constants and closed collection sizes use this checked,
    // demand-driven interpreter. Guards dominate faults in unchosen branches.
    private readonly record struct Constant(Int128 Number, string? Text = null, ReadOnlyMemory<byte>? Bytes = null, PublishedRecord? Product = null, string[]? Lines = null);

    private static Constant EvaluateConstant(DataGraph graph, bool allowText, bool allowBytes = false,
        CheckedWorkMeter? meter = null, BuildRecorder? recorder = null)
    {
        meter?.Charge(new(graph.Nodes.Length, 0, 0));
        var values = new Constant?[graph.Nodes.Length + 1];
        // Expansion copies a helper's literal into every call. Match the checked
        // runner's first-use charge within this initializer only. Relocated source
        // spans distinguish equal literals at different sites. A template can
        // synthesize different strings at the same span.
        Dictionary<(TextSpan, string?, ByteConstant?), Constant>? literals = null;
        Dictionary<int, Exception>? failures = null;
        int materialized = 0;
        var utf8 = new UTF8Encoding(false, true);
        Constant Get(int id)
        {
            if (values[id] is { } cached) return cached;
            if (failures != null && failures.TryGetValue(id, out var error)) throw error;
            Constant result;
            bool reused;
            try { result = Evaluate(id, out reused); }
            catch (Exception e) when (FoldFault(e))
            {
                // Different operands can demand the same failing subexpression.
                // Memoize the fault just as we memoize a successful value.
                if (recorder != null && failures?.ContainsValue(e) != true)
                    RecordFold(recorder, graph.Nodes[id - 1], values,
                        ScalarRunner.Classify(e)?.ToString() ?? "InvalidValue", true, false);
                (failures ??= [])[id] = e;
                throw;
            }
            if (recorder != null && values[id].HasValue)
                RecordFold(recorder, graph.Nodes[id - 1], values, Preview(result), false, reused);
            return result;
        }

        Constant Evaluate(int id, out bool reused)
        {
            reused = false;
            var node = graph.Nodes[id - 1];
            foreach (int guard in node.Guards)
                if ((Get(Math.Abs(guard)).Number != 0) != (guard > 0)) return default;
            foreach (int predecessor in node.After) Get(predecessor);
            // Strict inputs settle before the operation scans or reserves
            // anything. A policy failure escapes even if a sibling has already
            // faulted. Select alone demands just one arm.
            if (meter != null && (allowText || allowBytes) && node.Inputs.Length > 1 && node.Op != "Select")
            {
                Exception? first = null;
                foreach (int input in node.Inputs)
                {
                    try { Get(input); }
                    catch (Exception e) when (FoldFault(e)) { first ??= e; }
                }
                if (first != null) throw first;
            }
            bool shared = meter != null && !node.CallSites.IsEmpty && node.Op is "Text" or "Bytes";
            var key = (node.Span, node.Text, node.Bytes);
            if (shared && (literals ??= []).TryGetValue(key, out var literal))
            {
                reused = true;
                values[id] = literal;
                return literal;
            }
            Constant Arg(int n) => Get(node.Inputs[n]);
            Int128 Number(int n) => Arg(n).Number;
            string Kind(int n) => graph.Nodes[node.Inputs[n] - 1].Kind.ToString().ToLowerInvariant();
            object Scalar(int n) => Integral.FromNumber(Kind(n), Number(n));
            string Text(int n)
            {
                string text = Arg(n).Text ?? throw new InvalidDataException("Expected text.");
                meter?.Charge(new(0, 0, utf8.GetByteCount(text)));
                return text;
            }
            ReadOnlyMemory<byte> Bytes(int n)
            {
                var data = Arg(n).Bytes ?? throw new InvalidDataException("Expected bytes.");
                if (node.Op is not ("ByteCount" or "ByteAt" or "Slice" or "Retain"))
                    meter?.Charge(new(0, 0, data.Length));
                return data;
            }
            if (node.Bytes != null) meter?.EnsureDataSpace(node.Bytes.Length);
            Constant result = node.Op switch
            {
                "Copy" => Arg(0),
                "Select" => Number(0) != 0 ? Arg(1) : Arg(2),
                "Text" when allowText => new(0, node.Text!),
                "Bytes" when allowBytes => new(0, Bytes: node.Bytes!.ToArray()),
                "Unhex" when allowBytes => Unhex(Text(0)),
                "Unbase64" when allowBytes => Base64(Text(0)),
                "Utf8" when allowBytes => Utf8(Text(0)),
                "Byte" when allowBytes => Octet(Number(0)),
                "ByteCount" when allowBytes => new(Bytes(0).Length),
                "ByteAt" when allowBytes => new(At(Bytes(0), (int)Number(1))),
                "Slice" when allowBytes => new(0, Bytes: Bytes(0).Slice((int)Number(1), (int)Number(2))),
                "Retain" when allowBytes => Join(Bytes(0), default),
                "ConcatBytes" when allowBytes => Join(Bytes(0), Bytes(1)),
                "ReplaceByte" when allowBytes => Replace(Bytes(0), (int)Number(1), (int)Number(2)),
                "DecodeUtf8" or "Hex" or "Base64" when allowBytes => Encoded(node.Op, Bytes(0)),
                "Concat" when allowText => new(0, Concat(Text(0), Text(1))),
                "Trim" when allowText => new(0, Trim(Text(0))),
                "ParseInt" when allowText => new(ParseInt(Text(0))),
                "FormatInt" or "FormatLong" when allowText => new(0, Number(0).ToString(CultureInfo.InvariantCulture)),
                "FormatPrimitive" when allowText => new(0, Integral.Format(Scalar(0))),
                "CodePoint" when allowText => new(0, new Rune((int)Number(0)).ToString()),
                "Length" when allowText => new(Text(0).Length),
                "CodePointCount" when allowText => new(Text(0).EnumerateRunes().Count()),
                "CodePointRange" when allowText => new(0, TextRanges.Slice(Text(0), (int)Number(1), (int)Number(2))),
                "CodePointAt" when allowText => new(PointAt(Text(0), (int)Number(1))),
                _ => new(Numeric())
            };
            if (meter != null && node.Op is not ("Copy" or "Select" or "Slice"))
            {
                int size = result.Text is { } text ? utf8.GetByteCount(text) : result.Bytes?.Length ?? 0;
                if (size != 0) meter.Charge(new(0, 0, size));
            }
            if (shared) literals!.Add(key, result);
            values[id] = result;
            return result;

            Int128 Numeric() => node.Op switch
            {
                "Const" => node.Literal!.Value,
                "Flag" => Number(0),
                "Truth" => Number(0) != 0 ? 1 : 0,
                "Not" => Number(0) == 0 ? 1 : 0,
                "Same" when Kind(0) == "text" => Text(0) == Text(1) ? 1 : 0,
                "Different" when Kind(0) == "text" => Text(0) != Text(1) ? 1 : 0,
                "Same" => Number(0) == Number(1) ? 1 : 0,
                "Different" => Number(0) != Number(1) ? 1 : 0,
                "Greater" => Number(0) > Number(1) ? 1 : 0,
                "AtMost" => Number(0) <= Number(1) ? 1 : 0,
                "AtLeast" => Number(0) >= Number(1) ? 1 : 0,
                "Less" => Number(0) < Number(1) ? 1 : 0,
                "WithBit" or "WithBitEnd" => Integral.Number(Integral.WithBit(Kind(0), Scalar(0), Scalar(1),
                    (Bit)Scalar(2), node.Op == "WithBitEnd")),
                "CastChecked" or "BitAt" or "BitAtEnd" or "BitNot" or "ConstU64" =>
                    Integral.Number(Integral.Apply(node.Op, node.Kind.ToString().ToLowerInvariant(),
                        Scalar(0), node.Inputs.Length == 2 ? Scalar(1) : null)),
                _ when Integral.Extended(node.Kind.ToString().ToLowerInvariant()) =>
                    Integral.Number(Integral.Apply(node.Op, Kind(0), Scalar(0), Scalar(1))),
                "Add" or "Sub" or "Mul" or "Div" or "Mod" or "Const64" or
                    "BitAnd" or "BitOr" or "BitXor" or "Shl" or "Shr" or "Ushr" or
                    "RotateLeft" or "RotateRight" or "Widen" or "Narrow" or "Nonzero" =>
                    CheckedInteger.Apply(node.Op, node.Kind == TextKind.Long ? "long" : "int",
                        checked((long)Number(0)), node.Inputs.Length == 2 ? checked((long)Number(1)) : 0),
                _ => throw new InvalidDataException($"Unsupported constant operation '{node.Op}'.")
            };
        }
        return Get(graph.Result);

        Constant Octet(Int128 value)
        {
            meter?.EnsureDataSpace(1);
            return Owned([checked((byte)value)]);
        }

        Constant Owned(byte[] data)
        {
            Reserve(data.Length, octets: true);
            return new(0, Bytes: data);
        }

        Constant Join(ReadOnlyMemory<byte> left, ReadOnlyMemory<byte> right)
        {
            meter?.EnsureDataSpace((long)left.Length + right.Length);
            return Owned([.. left.Span, .. right.Span]);
        }

        Constant Encoded(string op, ReadOnlyMemory<byte> bytes)
        {
            meter?.EnsureDataSpace(op switch
            {
                "Hex" => 2L * bytes.Length,
                "Base64" => 4L * ((bytes.Length + 2) / 3),
                _ => CheckedWorkMeter.DecodedSize(bytes.Span)
            });
            string value = op switch
            {
                "Hex" => Convert.ToHexStringLower(bytes.Span),
                "Base64" => Convert.ToBase64String(bytes.Span),
                _ => utf8.GetString(bytes.Span)
            };
            Reserve(value.Length);
            return new(0, value);
        }

        Constant Unhex(string text)
        {
            meter?.EnsureDataSpace(CheckedWorkMeter.HexSize(text));
            return Owned(Convert.FromHexString(text));
        }

        Constant Utf8(string text)
        {
            meter?.EnsureDataSpace(utf8.GetByteCount(text));
            return Owned(utf8.GetBytes(text));
        }

        Constant Base64(string value)
        {
            meter?.EnsureDataSpace(CheckedWorkMeter.Base64Size(value));
            byte[] data = Convert.FromBase64String(value);
            if (Convert.ToBase64String(data) != value)
                throw new InvalidDataException("Expected canonical padded Base64.");
            return Owned(data);
        }

        static int At(ReadOnlyMemory<byte> data, int index) =>
            (uint)index < (uint)data.Length ? data.Span[index] :
                throw new InvalidDataException("Byte index out of range.");

        Constant Replace(ReadOnlyMemory<byte> data, int index, int digit)
        {
            meter?.EnsureDataSpace(data.Length);
            At(data, index);
            var copy = data.ToArray();
            copy[index] = checked((byte)digit);
            return Owned(copy);
        }

        string Concat(string left, string right)
        {
            meter?.EnsureDataSpace((long)utf8.GetByteCount(left) + utf8.GetByteCount(right));
            Reserve(left.Length + right.Length);
            return left + right;
        }

        string Trim(string text)
        {
            // The runtime and JavaScript use ECMAScript whitespace. In
            // particular, trim U+FEFF and preserve U+0085.
            const string whitespace = "\t\n\v\f\r \u00a0\u1680\u2000\u2001\u2002\u2003\u2004\u2005\u2006\u2007" +
                "\u2008\u2009\u200a\u2028\u2029\u202f\u205f\u3000\ufeff";
            var trimmed = text.AsSpan().Trim(whitespace);
            if (trimmed.Length == text.Length) return text;
            meter?.EnsureDataSpace(utf8.GetByteCount(trimmed));
            Reserve(trimmed.Length);
            return trimmed.ToString();
        }

        void Reserve(int units, bool octets = false)
        {
            if (octets && units > TextConstants.MaxBodyBytes)
                throw new InvalidDataException($"Bytes exceed {TextConstants.MaxBodyBytes} octets.");
            if (units > 1_048_576) throw new InvalidDataException("Text exceeds 1048576 UTF-16 units.");
            if ((materialized += units) > 8_388_608)
                throw new InvalidDataException(allowBytes
                    ? "Intermediate bytes and UTF-16 units exceed 8388608 per initializer."
                    : "Intermediate text exceeds 8388608 UTF-16 units per initializer.");
        }

        static int ParseInt(string text) =>
            int.TryParse(text, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out int n) &&
                n.ToString(CultureInfo.InvariantCulture) == text
                ? n : throw new InvalidDataException("Expected canonical signed 32-bit integer.");

        static int PointAt(string text, int index)
        {
            if (index >= 0)
                foreach (var rune in text.EnumerateRunes())
                    if (index-- == 0) return rune.Value;
            throw new ArgumentOutOfRangeException(nameof(index));
        }
    }
}
