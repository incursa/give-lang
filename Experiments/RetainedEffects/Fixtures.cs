// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

internal static class Fixtures
{
    public const string Rates = """
        namespace Rates;
        private int Scale(int n) { return n*2; }
        public int Cost(int n, int spare) { return Scale(n)+1; }
        public int Total(int n) {
            var total=0;
            for(var i=0;i<n;i++){total=total+Scale(i);}
            return total;
        }
        """;
    public const string Api = """
        namespace Api;
        import Rates;
        read int Source(int n);
        read int Spare(int n);
        ordered ledger int Append(int n);
        ordered journal(alpha, beta) int Post(int n);
        private record Ticket {int code; requires Positive;}
        private bool Positive(int code){return code>0;}
        private const int Base=Total(4);

        public int Inline(int n){
            var load=(int x)=>Source(x);
            return load(n)+load(n);
        }
        public int Hidden(int n){
            var cold=Cost(Spare(n),Source(n));
            return n;
        }
        public int Price(int n) {
            var amount=Source(n);
            var alias=amount;
            var quote=(int x)=>Cost(x,alias);
            var price=quote(alias);
            return price+amount;
        }
        public int Lazy(int n) {
            return Cost(Source(n),Spare(n));
        }
        public int Capture(int n) {
            var fee=Source(n);
            var add=(int x)=>x+fee;
            fee=Spare(n);
            return add(1)+add(2);
        }
        public int Record(int n) requires (n>0) {
            var posted=Append(n);
            return Base;
        }
        public int Batch(int n) {
            var total=0;
            for(var i=0;i<n;i++){var wrote=Append(i);total=total+i;}
            return total;
        }
        public int Dormant(int n) {
            if(n>0){return 1;}
            return Source(n);
        }
        public int Grouped(int n){ var posted=Post(n); return n; }
        public int Checked(int n){ var t=Ticket(n); return Append(t.code); }
        public int Fixed(int n){return n+Base;}
        """;
}
