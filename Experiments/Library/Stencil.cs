// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using Expr = Monad.Library.ByteTransform.Expr;

namespace Monad.Library;

// A disjoint byte output from a fixed neighborhood of one immutable input.
// The two skips and row edges are the source's actual zero branches. Never
// infer behavior for out-of-range reads from an assumed image dimension.
internal sealed record Stencil(int Prefix, int Suffix, int Width, Expr Expression, int[] Offsets)
{
    private static InvalidDataException Reject(string reason) =>
        new($"GV3010: cannot split byte neighborhood ({reason}).");

    internal static Stencil Prove(Expr source, Expr value)
    {
        int budget = 2048;
        var offsets = new SortedSet<int>();
        int prefix = 0, suffix = 0, width = 0;
        const int maximum = Monad.Runtime.Library.MaxUnits;

        // A return statement uses a nonzero flow flag followed by the
        // selected value. Only collapse the exact same guard occurrence.
        static Expr Simplify(Expr e)
        {
            if (e is { Op:"Select", Args:[{Op:"Select", Args:[var flag,
                {Op:"Const",Value:3},{Op:"Const",Value:0}]},
                {Op:"Select",Args:[var test,var yes,_]},var no]} && flag == test)
                return new("Select",flag,yes,no);
            return e;
        }

        void Visit(int depth)
        {
            if (depth > 96 || --budget < 0) throw Reject("expression budget");
        }
        // Allow constant shifts of the current index. Every intermediate
        // stays inside the signed int domain, even at maximum input length.
        int Address(Expr e, bool indexed = false, int depth = 0)
        {
            Visit(depth);
            long v = e.Op switch
            {
                "Index" when indexed => 0,
                "Const" when !indexed => e.Value,
                "Add" => (long)Address(e.Args[0],indexed,depth+1) + Address(e.Args[1],false,depth+1),
                "Sub" => (long)Address(e.Args[0],indexed,depth+1) - Address(e.Args[1],false,depth+1),
                _ => throw Reject("expected a fixed offset")
            };
            return v is >= -maximum and <= maximum ? (int)v : throw Reject("offset budget");
        }

        value = Simplify(value);
        if (value is {Op:"Select",Args:[{Op:"Less",Args:[{Op:"Index"},var lo]},
            {Op:"Const",Value:0},var afterLo]})
        {
            prefix = Address(lo);
            value = Simplify(afterLo);
        }
        if (value is {Op:"Select",Args:[{Op:"AtLeast",Args:[{Op:"Index"},
            {Op:"Sub",Args:[var extent,var hi]}]},
            {Op:"Const",Value:0},var afterHi]} &&
            (extent.Op == "Length" && source.Op == "Input" ||
             extent is {Op:"Extent",Args:[var buffer]} && buffer == source))
        {
            suffix = Address(hi);
            value = Simplify(afterHi);
        }
        if (prefix < 0 || suffix < 0) throw Reject("negative margin");
        if (value is {Op:"Select",Args:[{Op:"Same",Args:[{Op:"Mod",Args:[{Op:"Index"},var stride]} x,
            {Op:"Const",Value:0}]},{Op:"Const",Value:0},var rest]})
        {
            width = Address(stride);
            if (width < 3 || Simplify(rest) is not {Op:"Select",Args:[
                {Op:"Same",Args:[var y,var right]},{Op:"Const",Value:0},var inner]} ||
                x != y || Address(right) != width-1) throw Reject("unproved row boundary");
            value = inner;
        }

        (Expr Node, int Low, int High) Check(Expr e, int depth)
        {
            Visit(depth);
            e = Simplify(e);
            if (e.Op == "Read")
            {
                int offset = Address(e.Args[1],true);
                if (e.Args[0] != source || offset < -prefix || offset > suffix)
                    throw Reject("sample outside the guarded input");
                offsets.Add(offset);
                return (new Expr("Tap") { Value = offset },0,255);
            }
            if (e.Op == "Const" && e.Value is >= short.MinValue and <= short.MaxValue)
                return (e,e.Value,e.Value);
            if (e is {Op:"Select",Args:[{Op:"Less",Args:[var arg,{Op:"Const",Value:0}]},
                {Op:"Sub",Args:[{Op:"Const",Value:0},var neg]},var pos]} && arg == neg && arg == pos)
            {
                var a = Check(arg,depth+1);
                if (a.Low == short.MinValue) throw Reject("absolute value overflow");
                return (new("Abs",a.Node),0,Math.Max(-a.Low,a.High));
            }
            if (e is {Op:"Select",Args:[{Op:"Greater",Args:[var test,{Op:"Const"} ceiling]},
                {Op:"Const"} limit,var smaller]} && test == smaller && ceiling.Value == limit.Value &&
                limit.Value is >= 0 and <= 255)
            {
                var a = Check(smaller,depth+1);
                return (new("Min",a.Node,limit),Math.Min(a.Low,limit.Value),Math.Min(a.High,limit.Value));
            }
            if (e.Op is not ("Add" or "Sub" or "Mul" or "Div")) throw Reject("unsupported pixel operation " + e.Op);
            var l = Check(e.Args[0],depth+1);
            var r = Check(e.Args[1],depth+1);
            int k = r.Node.Value;
            (int low, int high) = e.Op switch
            {
                "Add" => (l.Low+r.Low,l.High+r.High),
                "Sub" => (l.Low-r.High,l.High-r.Low),
                "Mul" when l.Low >= 0 && r.Low >= 0 => (l.Low*r.Low,l.High*r.High),
                "Div" when r.Node.Op=="Const" && k>0 && (k & (k-1))==0 && l.Low>=0 => (l.Low/k,l.High/k),
                _ => throw Reject("unproved pixel arithmetic")
            };
            if (low<short.MinValue || high>short.MaxValue) throw Reject("16-bit intermediate");
            return (new(e.Op,l.Node,r.Node),low,high);
        }

        var pixel = Check(value,0);
        if (pixel.Low < 0 || pixel.High > 255 || offsets.Count == 0) throw Reject("unproved byte result");
        return new(prefix,suffix,width,pixel.Node,[..offsets]);
    }
}
