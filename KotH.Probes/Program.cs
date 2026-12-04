using System;
using System.Globalization;
using System.IO;
using KotH.Probes.Harness;
using KotH.Probes.Probes;
using KotH.Shared.Hosting;

// Decimal points everywhere; the Unity reference logs were converted to match.
CultureInfo.DefaultThreadCurrentCulture = CultureInfo.InvariantCulture;
CultureInfo.CurrentCulture = CultureInfo.InvariantCulture;

string name = args.Length > 0 ? args[0] : "";
string repo = FindRepo();
string dump = Path.Combine(repo, "Reference", "unity", "dump");

Probe probe = name switch
{
    "worldquery" => new WorldQueryProbe(dump),
    "rotation" => new RotationProbe(dump),
    "slopejump" => new SlopeJumpProbe(),
    "crest" => new CrestProbe(),
    "impact" => new ImpactProbe(),
    "jumpheight" => new JumpHeightProbe(),
    "slide" => new SlideProbe(),
    "sprint" => new SprintProbe(),
    "melee" => new MeleeProbe(),
    "blaster" => new BlasterProbe(),
    "dash" => new DashProbe(),
    "step" => new StepProbe(),
    "determinism" => new DeterminismProbe { PrintHashes = Array.IndexOf(args, "hashes") > 0 },
    "clock" => new ClockProbe(dump),
    "stairrun" => new StairRunProbe(),
    "rampfoot" => new RampFootProbe(),
    "crouchedge" => new CrouchEdgeProbe(),
    "ladder" => new LadderProbe { OnMap = args.Length > 1 && args[1] == "map", Corners = args.Length > 1 && args[1] == "corners" },
    "edgeslip" => new EdgeSlipProbe { Measure = Array.IndexOf(args, "measure") > 0 },
    "knockback" => new KnockbackProbe(),
    "thirdperson" => new ThirdPersonProbe(),
    "wallknock" => new WallKnockProbe { Trace = Array.IndexOf(args, "trace") > 0 },
    "capture" => new CaptureProbe(),
    "chain" => new ChainProbe(),
    "netstate" => new NetStateProbe(),
    "netplay" => new NetPlayProbe(),
    "password" => new PasswordProbe(),
    "migrate" => new MigrateProbe(),
    "secure" => new SecureProbe(),
    "hostile" => new HostileProbe(repo),
    "custommap" => new CustomMapProbe(repo),
    "progress" => new ProgressProbe(),
    "tutorial" => new TutorialProbe(),
    "alloc" => new AllocProbe(),
    "modes" => new ModesProbe { Which = args.Length > 1 ? args[1] : "mighty" },
    "bots" => new BotProbe
    {
        Stats = args.Length > 2 && args[1] == "stats" ? int.Parse(args[2]) : 0,
        Climb = args.Length > 1 && args[1] == "climb" ? (args.Length > 2 ? int.Parse(args[2]) : 1) : 0,
        Lab = args.Length > 1 && args[1] == "jumplab" ? (args.Length > 2 ? int.Parse(args[2]) : 200) : 0,
        Reach = args.Length > 1 && args[1] == "reach" ? (args.Length > 2 ? args[2] : Maps.Atrium) : null,
        Rounds = args.Length > 1 && args[1] == "rounds" ? (args.Length > 2 ? int.Parse(args[2]) : 3) : 0,
        Duel = args.Length > 1 && args[1] == "duel" ? (args.Length > 2 ? int.Parse(args[2]) : 600) : 0,
    },
    _ => null,
};

if (probe == null)
{
    Console.Error.WriteLine("Usage: KotH.Probes <worldquery|rotation|slopejump|crest|impact|jumpheight|slide|sprint|melee|blaster|dash|step|determinism|clock|stairrun|rampfoot|crouchedge|edgeslip|ladder|knockback|thirdperson|wallknock|capture|chain|netstate|netplay|password|migrate|secure|hostile|custommap|progress|alloc|modes|bots>");
    return 64;
}

using var world = new HeadlessWorld();

// 600 s of simulated time, the watchdog the Unity runners meant to have.
return probe.Run(world, 24000);

static string FindRepo()
{
    for (var d = new DirectoryInfo(AppContext.BaseDirectory); d != null; d = d.Parent)
        if (File.Exists(Path.Combine(d.FullName, "KotH.slnx")))
            return d.FullName;
    return Directory.GetCurrentDirectory();
}
