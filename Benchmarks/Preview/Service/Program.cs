// This alias affects only the benchmark build of EntryService. Admission,
// scheduling, framing and staged publication use the production source.
global using EntryRunner = Benchmarks.CalendarControl;
using System.Runtime.CompilerServices;
using Monad.Computation;
using Monad.MapExecution;

if (args is not (["--serve", _, "--calendar", "--workers", _] or ["--profile", _, _]))
    throw new ArgumentException("Expected --serve PACKAGE --calendar --workers COUNT");
using var input = File.OpenRead(args[1]);
if (input.Length > EntryPackage.MaxBytes) throw new InvalidDataException("Oversized entry package.");
var bytes = new byte[input.Length];
input.ReadExactly(bytes);
var package = EntryPackage.Read(bytes);
string[] routes = ["Calendar.Api.Book", "Calendar.Api.Contains", "Calendar.Api.Duration", "Calendar.Api.Overlap"];
if (!package.Exports.Order(StringComparer.Ordinal).SequenceEqual(routes))
    throw new InvalidDataException("This control is specific to the four calendar entries.");
if (args[0] == "--profile") return new Benchmarks.Profile().Measure(package, args[2]);
return EntryService.Run(package, args[2..]);

namespace Benchmarks
{
    internal sealed class CalendarControl(LinkedEntry entry, Func<HostBinding, object[], object> host)
    {
        private const long Max = 3155378975999999999;
        private static readonly ConditionalWeakTable<object, EffectDomain> Applications = new();
        private readonly EffectDomain effects = Applications.GetValue(entry.Application, _ => new());

        // EntryService also binds the real runner with optional host policy.
        // This fixed control has no loops and accepts only the default policy.
        public CalendarControl(LinkedEntry entry, Func<HostBinding, object[], object> host,
            EffectDomain? domain, int specializationSlots, int? callLimit) : this(entry, host)
        {
            if (domain != null || specializationSlots != 65536 || callLimit != null)
                throw new NotSupportedException("Use the production runner for custom policy.");
        }

        public object RunChecked(object[] args, CancellationToken token, IterationOptions? iterations = null) =>
            throw new NotSupportedException("Use the production checked runner.");

        public object Run(object[] args, CancellationToken token, IterationOptions? iterations)
        {
            if (iterations != null) throw new NotSupportedException("Use the production runner for loop policy.");
            return Run(args, token);
        }

        public object Run(object[] args, CancellationToken token)
        {
            object Host(string name, object[] values)
            {
                var binding = entry.Bindings[name];
                return effects.Scope(binding.Scope!).RunExclusive(() =>
                {
                    object result = host(binding, values);
                    token.ThrowIfCancellationRequested();
                    return result;
                }, token);
            }

            token.ThrowIfCancellationRequested();
            bool book = entry.Entry.Name == "Calendar.Api.Book";
            if (book && !(bool)Host("host.Calendar.Api.Admit", [])) return -1L;
            long a = (long)args[0], b = (long)args[1];
            if (a < 0 || a > b || b > Max) throw new ContractException();
            if (entry.Entry.Name == "Calendar.Api.Duration") return checked(b - a);
            long c = (long)args[2];
            if (entry.Entry.Name == "Calendar.Api.Contains")
            {
                if (c is < 0 or > Max) throw new ContractException();
                return a <= c && c < b;
            }
            long d = (long)args[3];
            if (c < 0 || c > d || d > Max) throw new ContractException();
            long ticks = Math.Max(0L, checked(Math.Min(b, d) - Math.Max(a, c)));
            if (book) Host("host.Calendar.Api.Publish", [ticks]);
            return ticks;
        }
    }
}
