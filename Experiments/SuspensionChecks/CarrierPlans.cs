// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Monad.Computation;


// Direct authoring with primitive graph constructors. The express read comes first
// in the wire. The first field of an Options product is the parcel quote.
internal static class CarrierPlans
{
    const string carrier = "record.Estimate.service.int.cents.int@unit.Carrier";
    const string options = "record.Options.parcel.(Estimate.service.int.cents.int).express.(Estimate.service.int.cents.int)@unit.Carrier";
    public const string pair = "Carrier.Compare";
    public static readonly string[] Roots = [pair, "Desk.Service", "Desk.Standard", "Desk.Extra", "Desk.Shared", "Desk.Total", "Desk.Fallback", "Desk.Audited"];

    public static byte[] Emit(bool negative = false)
    {
        return new EntryPackage([.. Roots.Select(root => Author(root, negative))], [.. Roots], null, null,
            [new(pair, ["int"], options)]).Write();
    }
    static NamedPlan Author(string root, bool negative)
    {
        List<Activity> cells = [];
        int Cell(string op, int[] arguments, string type = "int", int[]? guards = null, int[]? after = null,
                 Form form = Form.Apply, int? literal = null, Effect effect = Effect.Pure)
        {
            int id = cells.Count + 1;
            cells.Add(new(id, form, op, type, [.. arguments], [.. guards ?? []], [.. after ?? []], effect, Literal: literal));
            return id;
        }
        int Integer(int n) => Cell("Const", [], form: Form.Constant, literal: n);
        int Read(int id) => Cell("host.Carrier.Rate", [id], effect: Effect.Read);
        int count = Cell("Parameter", [], form: Form.Argument, literal: 0);
        int fast = Integer(18), basic = Integer(17);
        int fastRate = Read(fast), baseRate = Read(basic);
        int fastCost = Cell("Mul", [count, fastRate]), baseCost = Cell("Mul", [count, baseRate]);
        int express = Cell("Record", [fast, fastCost], carrier);
        int parcel = Cell("Record", [basic, baseCost], carrier);
        int prices = Cell("Record", [parcel, express], options);
        int Pick(int layer, int field) => Cell("Field." + field, [Cell("Field." + layer, [prices], carrier)]);
        int Choose()
        {
            int cents = Pick(0, 1);
            int eligible = Cell("Flag", [Cell("AtLeast", [cents, Integer(0)], "bool")]);
            int yes = Cell("Copy", [cents], guards: [eligible]);
            int no = Cell("Copy", [Pick(2, 1)], guards: [-eligible]);
            return Cell("Select", [eligible, yes, no], form: Form.Select);
        }
        int result = root switch
        {
            pair => prices,
            "Desk.Service" => Pick(0, 0),
            "Desk.Standard" => Pick(0, 1),
            "Desk.Extra" => Cell("Sub", [Pick(2, 1), Pick(0, 1)]),
            "Desk.Total" => Cell("Add", [Pick(0, 1), Pick(2, 1)]),
            "Desk.Shared" => Cell("Add", [Pick(0, 1), Pick(0, 1)]),
            "Desk.Fallback" => Choose(),
            "Desk.Audited" => Cell("Copy", [basic], after: [prices]),
            _ => throw new InvalidDataException(root)
        };
        // Deliberately distinct valid programs should fail the external oracle.
        if (negative)
            result = root switch
            {
                pair => Cell("Record", [express, parcel], options),
                "Desk.Audited" => Cell("Copy", [basic]),
                "Desk.Extra" => Cell("Sub", [Pick(0, 1), Pick(2, 1)]),
                "Desk.Shared" => Cell("Add", [Pick(0, 1), Pick(2, 1)]),
                _ => result
            };
        return new(root, Plan.Create([.. cells], result));
    }
}
