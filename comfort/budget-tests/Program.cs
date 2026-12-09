using ParallaxPlayer;
using Mode = ParallaxPlayer.ComfortBudget.Mode;

static void Require(bool condition, string name)
{
    if (!condition) throw new Exception(name);
}

foreach (var (cpu,gpu) in new[] { (1.1,.2), (.2,1.1) })
{
    var budget=new ComfortBudget();
    budget.Observe(0,cpu,gpu,false,false);
    Require(budget.State==Mode.Releasing && budget.Admit(80,1,12),"bounded release");
    Require(!budget.Admit(90,0,0) && budget.Probe,"cooldown after release");
    Require(!budget.Admit(289,0,0) && budget.Admit(290,0,0),"sparse probe");
    budget.Observe(307,.2,.4,true,false);
    Require(budget.Probe,"one fast probe cannot recover");
    budget.Observe(506,.2,1.1,true,false);
    budget.Observe(706,.2,.4,true,false);
    Require(budget.Probe,"slow probe interrupts recovery");
    budget.Observe(906,.2,.4,true,false);
    Require(budget.State==Mode.Active && budget.Admit(907,0,0),"second fast probe recovers");
}
foreach (var (cpu,gpu) in new[] { (4d,.2), (.2,4d), (.2,-1d), (double.NaN,.2), (.2,double.PositiveInfinity) })
{
    var budget=new ComfortBudget();
    budget.Observe(0,cpu,gpu,false,false);
    Require(budget.Probe && !budget.Admit(10,0,0),"invalid or severe timing");
}
foreach (var (queue,age) in new[] { (2,17), (1,35) })
{
    var budget=new ComfortBudget();
    Require(!budget.Admit(0,queue,age),"backlog rejected");
    Require(!budget.Admit(200,1,16),"probe waits for drain");
    Require(budget.Admit(201,0,0),"drained probe admitted");
}
var burst=new ComfortBudget();
Require(!burst.Admit(100,2,1) && burst.State==Mode.Active,"short queue still skips work");
Require(burst.Admit(104,0,0),"drained short queue resumes on a verified image");
Require(!burst.Admit(110,2,1) && !burst.Admit(118,2,9) && burst.Probe,"persistent queue cools");

var transient=new ComfortBudget();
transient.Observe(0,.2,1.4,false,false);
transient.Observe(16,.2,.3,false,false);
transient.Observe(32,.2,.3,false,false);
Require(transient.State==Mode.Releasing,"preserve release through two healthy samples");
transient.Observe(48,.2,.3,false,false);
Require(transient.State==Mode.Active,"recover from a measured transient");

var content=new ComfortBudget();
content.Observe(0,.2,.2,false,false);
for(int i=1;i<=3;i++) content.Observe(16*i,.2,.2,false,true);
Require(content.State==Mode.Veto && !content.Admit(100,0,0),"neutral streak skips analysis");
Require(content.Admit(128,0,0),"current image probed");
content.Observe(145,.2,.2,false,true);
Require(!content.Admit(228,0,0) && content.Admit(288,0,0),"persistent veto on 10 Hz source");
content.Observe(305,.2,.2,false,false);
Require(content.State==Mode.Active && content.Admit(306,0,0),"content recovered");
Console.WriteLine("CPU, GPU, invalid telemetry, queue, hysteresis, probe and recovery checks passed.");
