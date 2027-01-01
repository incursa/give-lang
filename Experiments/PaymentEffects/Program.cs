// SPDX-FileCopyrightText: Samuel McAravey
// SPDX-License-Identifier: Apache-2.0

using System.Text;
using Monad.Computation;
using Monad.MapExecution;
using RetainedEffects;
using static Fixture;
using static Review;

int checks = 0;
void Check(bool ok, string why)
{
    if (!ok) throw new Exception(why);
    checks++;
}
void Reject(Action action,string why)
{
    try { action(); }
    catch (InvalidDataException error) when (error.Message.Contains(why,StringComparison.Ordinal)) { checks++; return; }
    throw new Exception("Missing rejection for "+why);
}
static Ceiling Bound(string name, params HostRequirement[] allowed)
{
    var domain = new Domain(name,[..allowed]);
    return new(domain,domain.Id);
}
var app = Checkout();
if (args is ["--contract"]) { Console.Write(Encoding.UTF8.GetString(Infer(app,Root))); return; }
var service = Bound("Payments.Service",Quote,Charge,Rate,Discount,Log,Backup);
var callback = Bound("Payments.Fees",Rate,Discount);
var exact = Bound("Payments.Minimal",Quote,Charge,Rate);
var fees = Fixture.Callback();
var baseline = new Review(app,fees,service,callback);
var host = new HostPolicy([("north","bank","north.bank"),("north","journal","north.journal"),
    ("north","bank","north.other"),("south","bank","south.bank")]);
var deploy = new Deployment(host,"north",new(Quote),Providers());
var document = baseline.Manifest(deploy);
const string approved = "305AFDACCA0EBD20715FEB40F259EBD6959C1A6DCCC954161B623B2707C992FA";
Check(Pin(document)==approved,"baseline drift");
if (args is ["--manifest"]) { Console.Write(Encoding.UTF8.GetString(document)); return; }
if (args.Length!=0) throw new ArgumentException("Expected --contract or --manifest.");

var trace = new List<string>();
Check(Infer(app,Root).SequenceEqual(Infer(app,Root,exact)),"ceiling created additional uses");
Reject(()=>Infer(Checkout(log:true),Root,exact),"host.Pay.Log");
Reject(()=>Infer(app,Root,pure:true),"pure promise");
var local = Compile("namespace Local; private int A(int n){return 5/n;} public int F(int n){return A(n);}", "Local.F");
Check(Infer(local,"Local.F",pure:true).SequenceEqual(Infer(local,"Local.F")),"pure changed contract");
var ignored = Compile("namespace Local; read int Spare(int n); public int F(int n){var x=Spare(n);return n;}","Local.F");
Check(!Advisory.Read(ignored,"Local.F").Hosts.Single().Possible,"read should be dormant");
Reject(()=>Infer(ignored,"Local.F",pure:true),"pure promise");
var declared = new Review(app,fees,service,callback,exact);
Check(declared.Contract.SequenceEqual(baseline.Contract),"written bound changed inferred surface");
Check(Advisory.Read(app,Root).Calls.Count(e=>e.Target.StartsWith("Pay.Step",StringComparison.Ordinal))==16,"depth");
Check(baseline.Manifest(deploy with { Providers=[..deploy.Providers.Reverse()] }).SequenceEqual(document),"order");
Check(new Review(app,fees,Bound("Payments.Service",Backup,Log,Discount,Rate,Charge,Quote),callback)
    .Manifest(deploy).SequenceEqual(document),"domain ordering");
Reject(()=>new Review(app,fees,null,callback),"explicit bound");
Reject(()=>new Review(app,fees,service,null),"explicit bound");
Reject(()=>new Review(app,fees,service with { Expected=exact.Expected },callback),"Stale");
Reject(()=>new Review(Checkout(extra:true),fees,service,callback),"host.Pay.Admin");
Reject(()=>new Review(Checkout(receiver:"other"),fees,service,callback),"host.Pay.Charge");
Reject(()=>new Review(Checkout(log:true),fees,exact,callback),"host.Pay.Log");
Reject(()=>new Review(Checkout(log:true),fees,service,callback,exact),"host.Pay.Log");
Reject(()=>new Review(Checkout(dormant:true),fees,service,callback,exact),"host.Pay.Backup");
var broad = Bound("Payments.All",Quote,Charge,Rate,Read("Fees.Admin"));
Reject(()=>new Review(app,Fixture.Callback("Admin"),broad,callback),"host.Fees.Admin");
Reject(()=>new Review(app,Compile("namespace Fees; ordered send int Send(int x); public int Compute(int x){return Send(x);}",
    Review.Callback),service,callback),"callback effect");
Reject(()=>new Review(app,Compile("namespace Fees; public bool Compute(int x){return x>0;}",Review.Callback),
    service,callback),"signature");

void Upgrade(Review review, Deployment proposed, params string[] changes)
{
    Check(review.NewOrChangedSince(baseline).SequenceEqual(changes),"wrong effect change");
    var next = review.Manifest(proposed);
    Reject(()=>review.Relink(proposed,next,approved,trace.Add),"Unapproved");
    Reject(()=>review.Relink(proposed,document,approved,trace.Add),"Stale");
}
var logging = new Review(Checkout(log:true),fees,service,callback);
var logged = deploy with { Providers=[..deploy.Providers,Provider(Log,"north.journal")] };
var dormant = new Review(Checkout(dormant:true),fees,service,callback);
var spare = deploy with { Providers=[..deploy.Providers,Provider(Backup)] };
var substitute = new Review(app,Fixture.Callback("Discount"),service,callback);
var discount = deploy with { Providers=[deploy.Providers[0],Provider(Discount,delta:5)] };
Upgrade(logging,logged,Log.Name);
const string logPin = "4A00F7308F1EC2DEBD6CFEEC97DB83AE25F98D9E8B6524E107DE157D6673065A";
Check(baseline.NewOrChangedSince(logging).Length==0,"narrowed surface");
Reject(()=>baseline.Manifest(logged),"explicit grants");
Reject(()=>baseline.Relink(deploy,logging.Manifest(logged),logPin,trace.Add),"Stale");
Reject(()=>baseline.Relink(deploy,document,logPin,trace.Add),"Unapproved");
Upgrade(dormant,spare,Backup.Name);
Upgrade(substitute,discount,Discount.Name);
var bodyEdit = new Review(Checkout(2),fees,service,callback);
Check(bodyEdit.Contract.SequenceEqual(baseline.Contract),"private edit changed published uses");
Upgrade(bodyEdit,deploy);
Check(!Advisory.Read(Checkout(dormant:true),Root).Hosts.Single(h=>h.Contract.Name==Backup.Name).Possible,
    "lost dormant link requirement");
Upgrade(declared,deploy);
Deployment Bank(string scope) => deploy with { Providers=[Provider(Charge,scope),deploy.Providers[1]] };
Upgrade(baseline,Bank("north.other"));
Upgrade(baseline,Bank("south.bank") with { Target="south" });
Upgrade(baseline,deploy with { Providers=[deploy.Providers[0],Provider(Rate,delta:9)] });
Reject(()=>baseline.Manifest(deploy with {Target="unknown"}),"Unsupported target");
Reject(()=>baseline.Manifest(Bank("south.bank")),"target scope");
var revoked = deploy with {Host = new([("north","bank","north.other")])};
Reject(()=>baseline.Relink(revoked,document,approved,trace.Add),"target scope");
Reject(()=>baseline.Manifest(deploy with {Providers=[]}),"explicit grants");
Reject(()=>baseline.Manifest(spare),"explicit grants");
Reject(()=>dormant.Manifest(deploy),"explicit grants");
Reject(()=>baseline.Manifest(deploy with {Providers=[deploy.Providers[0],deploy.Providers[0]]}),"Duplicate");
var badLeaf = Compile("namespace Mock; read int Side(int x); public int Handle(int x){return Side(x);}",Leaf);
Reject(()=>baseline.Manifest(deploy with {Providers=[deploy.Providers[0],new(new(Rate),badLeaf)]}),"dependency");
var wrong = deploy with {Providers=[Provider(Charge with {Groups=["audit"]},"north.bank"),deploy.Providers[1]]};
var mismatch = baseline.Manifest(wrong);
Reject(()=>baseline.Relink(wrong,mismatch,Pin(mismatch),trace.Add),"incompatible");
foreach (string edit in new[]{"\"version\":1,", "\"Target\":\"north\",", "\"unknown\":true,"})
{
    var forged=Encoding.UTF8.GetBytes("{"+edit+Encoding.UTF8.GetString(document)[1..]);
    Reject(()=>baseline.Relink(deploy,forged,approved,trace.Add),"Unapproved");
    Reject(()=>baseline.Relink(deploy,forged,Pin(forged),trace.Add),"noncanonical");
}
Check(trace.Count==0,"review forced a provider");

void Exercise(Review review, Deployment request, string trusted, int expected, params string[] events)
{
    trace.Clear();
    var run = review.Relink(request,review.Manifest(request),trusted,trace.Add);
    Check(trace.Count==0,"link forced a provider");
    foreach (bool guided in new[]{false,true})
    {
        trace.Clear();
        try { run(0,guided); throw new Exception("Expected precondition failure"); }
        catch (ContractException) { Check(trace.Count==0,"validation forced a provider"); }
        Check(run(4,guided)==expected && trace.SequenceEqual(events),string.Join(",",trace));
    }
}
Exercise(baseline,deploy,approved,7,"host.Pay.Quote(4)","host.Fees.Rate(4)","host.Pay.Charge(7)");
// Separate fixed approvals for three reviewed fixtures. No path updates a pin.
Exercise(logging,logged,logPin,7,
    "host.Pay.Quote(4)","host.Fees.Rate(4)","host.Pay.Charge(7)","host.Pay.Log(7)");
Exercise(dormant,spare,"6386326CB35B5C4858A863E3F75F46F8C530B3A592CF4A2D81122FD814E4350B",7,
    "host.Pay.Quote(4)","host.Fees.Rate(4)","host.Pay.Charge(7)");
Exercise(substitute,discount,"46E18EA24C3A27A46B862759501E468D5CD64127DBDF2B0F2BE1F043A4F2D1E6",10,
    "host.Pay.Quote(4)","host.Fees.Discount(4)","host.Pay.Charge(10)");
Console.WriteLine($"additional operations requiring review: {string.Join(", ",new[]{logging,dormant,substitute}.SelectMany(r=>r.NewOrChangedSince(baseline)))}");
Console.WriteLine($"PASS {checks} payment checks");
