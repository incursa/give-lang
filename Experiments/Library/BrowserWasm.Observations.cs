// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;

namespace Monad.Library;

public static partial class BrowserWasm
{
    private sealed partial class Writer
    {
        // An i31 holds a settled failure code or zero for a skipped guard.
        // Ordinary integers use Word, even when small enough for i31.
        private const byte Failure = 0x6c;
        private bool observesFailures;

        // Catch just the private Give failure tag. Suspension and resource
        // exhaustion must reach their own handlers, never a recovery branch.
        private void CaptureFailure(Action produce)
        {
            if (!observesFailures) { produce(); return; }
            Op(2, Ref, 2, Int, 0x1f, 0x40, 1, 0, 0, 0);
            produce();
            Op(0x0c, 2); End(); Op(0); End();
            Op(0xfb, 28); // ref.i31
            End();
        }

        private void FailureCode(int local) { As(local, Failure); Op(0xfb, 30); }

        private void RethrowFailure()
        {
            if (observesFailures) Host("settled", "r");
        }

        private void DefaultValue(string type)
        {
            switch (type)
            {
                case "long": case "ulong": Long(0); Struct(WideWord); break;
                case "bool": case "bit": case "char": Number(0); Box(); break;
                case var _ when Integral.Integer(type): Number(0); Box(); break;
                case "bytes": Number(0); NewArray(Octets); break;
                case "text": Number(1); NewArray(Scalars); break;
                case "lines": Number(0); NewArray(Cells); break;
                default: throw Unsupported($"cannot default {type}");
            }
        }

        private void Observe(Activity a)
        {
            var args = a.Inputs;
            if (a.Name == "OptionalValue")
            {
                // Absence suppresses the payload, not a failing predicate.
                Integer(args[0]); If(Ref); Demand(args[1]); Else(); DefaultValue(a.Type); End();
                return;
            }

            CaptureFailure(() => Demand(args[0]));
            Set(2); Test(2, Failure); If(Ref);
            switch (a.Name)
            {
                case "FailureCode": case "RecordError": FailureCode(2); Box(); break;
                case "ValueOrDefault": DefaultValue(a.Type); break;
                case "Recover": case "RecoverRecord": Demand(args[1]); break;
                default: throw Unsupported($"cannot observe {a.Name}");
            }
            Else();
            if (a.Name is "FailureCode" or "RecordError") { Number(0); Box(); }
            else Get(2);
            End();
        }
    }
}
