// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

// null means a well-formed program with a binding error. Literal expected results
// keep these decisions independent of the compiler's own type comparison logic.
internal sealed record Probe(int Rule, string Name, string Source, int? Result)
{
    internal static Probe[] All()
    {
        const string declarations = """
            shape Contact { int Email; }
            interface IContact { int Email; }
            record Customer implements IContact { int Id; int Email; }
            record Employee { int Email; }
            """;

        static string Program(string parameter, string constructor = "Customer(a,b)", string field = "Email",
            string types = declarations) => $$"""
            {{types}}
            int main(){var a=1;var b=7;var c={{constructor}};var x=Send(c);return x;}
            int Send({{parameter}} p){return p.{{field}};}
            """;

        static string Nominal(string target, string actual) => $$"""
            type EmailId(int);
            type OtherId(int);
            shape Contact { {{target}} Email; }
            record Customer { {{actual}} Email; }
            int main(){
                var b=7;
                {{(actual == "int" ? "var c=Customer(b);" : $"var e={actual}(b);var c=Customer(e);")}}
                var x=Send(c);
                {{(target == "int" ? "return x;" : "var raw=value(x);return raw;")}}
            }
            {{target}} Send(Contact p){return p.Email;}
            """;

        return [
            new(1, "subset-second-field", Program("Contact"), 7),
            new(1, "subset-first-field", Program("Contact", "Customer(b,a)",
                types: "shape Contact { int Email; } record Customer { int Email; int Id; }"), 7),
            new(1, "no-implements-needed", Program("Contact", "Employee(b)"), 7),
            new(1, "missing-field", Program("Contact", "Employee(b)",
                types: "shape Contact { int Email; } record Employee { int Id; }"), null),
            new(1, "incomplete-subset", Program("Contact", "Employee(b)",
                types: "shape Contact { int Email; int Id; } record Employee { int Email; }"), null),

            new(2, "explicit-interface", Program("IContact"), 7),
            new(2, "implicit-interface", Program("IContact", "Employee(b)"), null),
            new(2, "incomplete-implementation", Program("IContact", "Customer(a)",
                types: "interface IContact { int Email; } record Customer implements IContact { int Id; }"), null),

            new(3, "exact-record", Program("Customer", field: "Id"), 1),
            new(3, "same-layout-different-record", Program("Customer", "Employee(a,b)",
                types: "record Customer { int Id; int Email; } record Employee { int Id; int Email; }"), null),

            new(4, "same-nominal", Nominal("EmailId", "EmailId"), 7),
            new(4, "different-nominal", Nominal("EmailId", "OtherId"), null),
            new(4, "int-for-nominal", Nominal("EmailId", "int"), null),
            new(4, "nominal-for-int", Nominal("int", "EmailId"), null),

            new(5, "scalar-return", Program("Customer"), 7),
            new(5, "record-return", """
                record Customer { int Email; }
                int main(){var b=7;var c=Customer(b);var x=Echo(c);return b;}
                Customer Echo(Customer p){return p;}
                """, null)
        ];
    }
}
