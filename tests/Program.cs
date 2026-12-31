using FlightLab;
using System.Numerics;
using static System.MathF;

if (args.FirstOrDefault() == "flybrain")
{
    try
    {
        if (args is ["flybrain", "intent", "check-input", .. var options] &&
            options is [] or ["--write" or "--verify", _])
            IntentSenseChecks.Run(options);
        else if (args is ["flybrain", "vision", "check"])
            Console.WriteLine($"PASS AF-03 {VisionChecks.Run()} camera checks");
        else if (args is ["flybrain", "avoid", "check"])
            ExplorationBatch.Avoidance(Directory.GetCurrentDirectory(), "check");
        else if (args is ["flybrain", "avoid", "verify" or "report", var avoidFolder])
            ExplorationBatch.Avoidance(Directory.GetCurrentDirectory(), args[2], avoidFolder);
        else if (args is ["flybrain", "avoid", "wait-cost" or "verify-cost", var costSource, var costModel, var costFolder])
            ExplorationBatch.WaitCosts(Directory.GetCurrentDirectory(), costSource, costModel, costFolder, args[2] == "wait-cost");
        else if (args is ["flybrain", "avoid", "neural" or "regression" or "holdout" or "route" or "bearing" or "timing" or "rate" or "verify" or "recompute" or "report" or "history" or "crossing" or "optics" or "onset" or "prefix" or "sampling" or "vertical" or "precision" or "rates" or "rate-windows" or "adaptive", var avoidDir, var avoidSource])
            ExplorationBatch.Avoidance(Directory.GetCurrentDirectory(), args[2], avoidDir, avoidSource);
        else if (args is ["flybrain", "companion", "check"])
            CompanionBatch.Run(Directory.GetCurrentDirectory());
        else if (args is ["flybrain", "companion", "verify", var companionDir])
            CompanionBatch.Run(Directory.GetCurrentDirectory(), companionDir);
        else if (args is ["flybrain", "companion", "turns", "recovery", var recoveryModel, var audit, .. var verifyRecovery] &&
            verifyRecovery is [] or ["--verify", _])
            CompanionBatch.Recovery(Directory.GetCurrentDirectory(), recoveryModel, audit, verifyRecovery.LastOrDefault());
        else if (args is ["flybrain", "companion", "turns", "pilot" or "duration" or "matrix" or "feedback" or "release" or "stop-search" or "delayed" or "fixed" or "channels" or "gaps" or "coefficients" or "switch-time" or "search-readout" or "search-gaps" or "search-factors" or "release-reference" or "release-timing", var turnSource, .. var verifyTurn] &&
            verifyTurn is [] or ["--verify", _])
            CompanionBatch.Turns(Directory.GetCurrentDirectory(), args[3], turnSource, verifyTurn.LastOrDefault());
        else if (args is ["flybrain", "companion", "search", var searchModel, .. var verifySearch] &&
            verifySearch is [] or ["--verify", _])
            CompanionBatch.Search(Directory.GetCurrentDirectory(), searchModel, verifySearch.LastOrDefault());
        else if (args is ["flybrain", "companion", "stages", var stagesModel, var dual, var stageLayouts, var holdout, var visibility, .. var verifyStages] &&
            verifyStages is [] or ["--verify", _])
            CompanionBatch.Stages(Directory.GetCurrentDirectory(), stagesModel, [dual, stageLayouts, holdout, visibility],
                verifyStages.LastOrDefault());
        else if (args is ["flybrain", "companion", "sight", var sightDir, var sightSource])
            CompanionBatch.SightReport(Directory.GetCurrentDirectory(), sightDir, sightSource);
        else if (args is ["flybrain", "companion", "report", var reportModel, .. var studies] && studies.Length is >= 1 and <= 6)
            CompanionBatch.Report(Directory.GetCurrentDirectory(), reportModel, studies);
        else if (args is ["flybrain", "companion", "signals" or "roles" or "dual" or "layouts" or "visibility" or "holdout" or "verify" or "recompute", var memoryDir, var memorySource])
            CompanionBatch.Study(Directory.GetCurrentDirectory(), args[2], memoryDir, memorySource);
        else if (args is ["flybrain", "twin", "check"])
            TwinBatch.Run(Directory.GetCurrentDirectory(), args[2]);
        else if (args is ["flybrain", "twin", "neural" or "verify" or "recompute" or "report", var twinDir, var twinSource])
            TwinBatch.Run(Directory.GetCurrentDirectory(), args[2], twinDir, twinSource);
        else if (args is ["flybrain", "twin", "verify" or "report", var teacherTwin])
            TwinBatch.Run(Directory.GetCurrentDirectory(), args[2], teacherTwin);
        else if (args is ["flybrain", "encounter", "check"])
            EncounterBatch.Run(Directory.GetCurrentDirectory(), args[2]);
        else if (args is ["flybrain", "encounter", "neural" or "recompute" or "verify" or "report", var encounterDir, var af02])
            EncounterBatch.Run(Directory.GetCurrentDirectory(), args[2], encounterDir, af02);
        else if (args is ["flybrain", "encounter", "verify" or "report", var localEncounter])
            EncounterBatch.Run(Directory.GetCurrentDirectory(), args[2], localEncounter);
        else if (args is ["flybrain", "pair", "check"])
            PairBatch.Record(Directory.GetCurrentDirectory());
        else if (args is ["flybrain", "pair", "verify" or "report", var pairDir])
            PairBatch.Verify(pairDir, args[2] == "report" ? Directory.GetCurrentDirectory() : null);
        else if (args is ["flybrain", "landmarks", "check"])
            ExplorationBatch.Landmarks(Directory.GetCurrentDirectory(), null);
        else if (args is ["flybrain", "landmarks", "neural", var target])
            ExplorationBatch.Landmarks(Directory.GetCurrentDirectory(), target);
        else if (args is ["flybrain", "landmarks", "verify" or "recompute" or "report", var evidenceDir])
            ExplorationBatch.Landmarks(Directory.GetCurrentDirectory(), evidenceDir, true, args[2] == "recompute", args[2] == "report");
        else if (args is ["flybrain", "explore", "baseline", .. var baselineArgs] &&
            baselineArgs is [] or ["--verify", _])
            ExplorationBaseline.Run(Directory.GetCurrentDirectory(), baselineArgs.LastOrDefault());
        else if (args is ["flybrain", "explore", "check"])
            ExplorationBatch.Record(Directory.GetCurrentDirectory());
        else if (args is ["flybrain", "explore", "observe"] or ["flybrain", "explore", "observe", "--fast"])
            ExplorationBatch.Observe(Directory.GetCurrentDirectory(), args.Length == 4);
        else if (args is ["flybrain", "explore", "verify-observation", var observation])
            ExplorationBatch.VerifyObservation(observation);
        else if (args is ["flybrain", "explore", "verify", var exploration])
            ExplorationBatch.Verify(exploration);
        else if (args is ["flybrain", "coast", "verify-game-set", _, _]
            or ["flybrain", "coast", "verify-game-set", _, _, "--against", _])
            CoastProtocolBatch.VerifyGameSet(Directory.GetCurrentDirectory(), args[3], args[4], args.Length == 7 ? args[6] : null);
        else if (args is ["flybrain", "coast", "verify-game", _] or ["flybrain", "coast", "verify-game", _, _]
            or ["flybrain", "coast", "verify-game", _, _, "--against", _])
            CoastProtocolBatch.VerifyGame(Directory.GetCurrentDirectory(), args[3], args.Length > 4 ? args[4] : null,
                args.Length == 7 ? args[6] : null);
        else if (args is ["flybrain", "coast", "paired", "report" or "verify-report", _, _, _, _, _])
            CoastProtocolBatch.PairedReport(Directory.GetCurrentDirectory(), args[3], args[4], args[5], args[6],
                args[7], args[8]);
        else if (args is ["flybrain", "coast", "paired", "check", _, _, _]
            or ["flybrain", "coast", "paired", "run" or "verify" or "recompute", _, _, _, _]
            or ["flybrain", "coast", "paired", "run" or "recompute", _, _, _, _, "--jobs", _])
            CoastProtocolBatch.Paired(Directory.GetCurrentDirectory(), args[3], args[4], args[5], args[6],
                args.Length > 7 ? args[7] : "", args.Length == 10 ? int.Parse(args[9]) : 1);
        else if (args is ["flybrain", "coast", "signals", "collect", _, _, _, _]
            or ["flybrain", "coast", "signals", "collect", _, _, _, _, "--jobs", _])
            CoastProtocolBatch.CollectSignals(Directory.GetCurrentDirectory(), args[4], args[5], args[6], args[7],
                args.Length == 10 ? int.Parse(args[9]) : 1);
        else if (args is ["flybrain", "coast", "signals", "fit" or "verify-fit", _, _, _, _, _]
            or ["flybrain", "coast", "signals", "report" or "verify", _, _, _, _, _, _])
            CoastProtocolBatch.FitSignals(Directory.GetCurrentDirectory(), args[3], args[4], args[5], args[6],
                args[7], args[8], args.Length == 10 ? args[9] : null);
        else if (args is ["flybrain", "coast", "signals", "reserve", var newReservation])
            CoastProtocolBatch.ReserveSignals(Directory.GetCurrentDirectory(), newReservation);
        else if (args is ["flybrain", "coast", "controls", "report" or "recompute", var parentDir, var resultsDir])
            CoastProtocolBatch.ControlDiagnostic(Directory.GetCurrentDirectory(), parentDir, resultsDir, args[3] == "recompute");
        else if (args is ["flybrain", "coast", "controls", "fit", var originalCoast, var controlFit])
            CoastProtocolBatch.ControlCommand(Directory.GetCurrentDirectory(), originalCoast, controlFit, "fit", "", 1);
        else if (args is ["flybrain", "coast", "controls", "run" or "verify", "regression" or "fresh", _, _]
            or ["flybrain", "coast", "controls", "run", "regression" or "fresh", _, _, "--jobs", _])
            CoastProtocolBatch.ControlCommand(Directory.GetCurrentDirectory(), args[5], args[6], args[3], args[4],
                args.Length == 9 ? int.Parse(args[8]) : 2);
        else if (args is ["flybrain", "coast", "recompute" or "audit", var frozenCoast, var reservation, var evaluation])
            CoastProtocolBatch.Diagnostic(Directory.GetCurrentDirectory(), frozenCoast, reservation, evaluation, args[2] == "recompute");
        else if (args is ["flybrain", "coast", "evaluate" or "verify-evaluation", var coastal, var layouts, var flights])
            CoastProtocolBatch.Evaluate(Directory.GetCurrentDirectory(), coastal, layouts, flights, args[2] == "verify-evaluation");
        else if (args is ["flybrain", "coast", "train", var seal, var teacherDir, var coastModel])
            CoastProtocolBatch.Fit(Directory.GetCurrentDirectory(), seal, teacherDir, coastModel);
        else if (args is ["flybrain", "coast", "teacher" or "verify-teacher", var commitment, var traces])
            CoastProtocolBatch.Teacher(Directory.GetCurrentDirectory(), commitment, traces, args[2] == "verify-teacher");
        else if (args is ["flybrain", "check", "--coast"] or ["flybrain", "check", "--coast", "--chrono"])
            CoastProtocolBatch.Run(Directory.GetCurrentDirectory(), args.Length == 4);
        else if (args is ["flybrain", "coast", "--verify", var coastBatch])
            CoastProtocolBatch.Verify(Directory.GetCurrentDirectory(), coastBatch);
        else if (args is ["flybrain", "holdout", "report", var sourceFile, var graphProof, var fitFolder, var holdoutBatch])
            FlightStudy.HoldoutReport(Directory.GetCurrentDirectory(), sourceFile, graphProof, fitFolder, holdoutBatch);
        else if (args is ["flybrain", "holdout", ..])
            FlightStudy.Holdout(Directory.GetCurrentDirectory(), args[2..]);
        else if (args is ["flybrain", "feedback-dev", ..])
            FeedbackDev.Run(Directory.GetCurrentDirectory(), args[2..]);
        else if (args is ["flybrain", "attribution", "report", var file, var proof, var fitDir, var flightDir])
            FlightStudy.AttributionReport(Directory.GetCurrentDirectory(), file, proof, fitDir, flightDir);
        else if (args is ["flybrain", "attribution", ..])
            FlightStudy.AttributionCommand(Directory.GetCurrentDirectory(), args[2..]);
        else if (args is ["flybrain", "check", "--attribution", _] or ["flybrain", "check", "--attribution", _, "--graphs"])
            FlightStudy.Attribution(Directory.GetCurrentDirectory(), args[3], args.Length == 5);
        else if (args is ["flybrain", "train", "--plan", "rewire-v1", "--model", var parent])
            FlightStudy.FitW(Directory.GetCurrentDirectory(), parent);
        else if (args is ["flybrain", "check", "--endurance", var elapsed, "--model", var b1])
            FlightStudy.VerifyClock(elapsed, b1);
        else if (args is ["flybrain", "check", "--study", var feedback])
            FlightStudy.Check(Directory.GetCurrentDirectory(), feedback);
        else if (args is ["flybrain", "study", "--report", var reportFile])
            FlightStudy.Dashboard(Directory.GetCurrentDirectory(), reportFile);
        else if (args is ["flybrain", "study", "--group", "A"])
            FlightStudy.Run(Directory.GetCurrentDirectory(), "A", "");
        else if (args is ["flybrain", "study", "--group", "W" or "B2", "--model", var studyModel])
            FlightStudy.Run(Directory.GetCurrentDirectory(), args[3], studyModel);
        else if (args is ["flybrain", "study", "--group", "feedback", "--model", var studyB1, "--controls", var comparison])
            FlightStudy.Run(Directory.GetCurrentDirectory(), "feedback", studyB1, comparison);
        else if (args is ["flybrain", "study", "--verify", var studyDir])
            FlightStudy.Verify(studyDir);
        else if (args is ["flybrain", "verify", "--run", var dir])
        {
            if (File.Exists(Path.Combine(dir, "frozen.json"))) TrainedBatch.Verify(dir);
            else if (File.Exists(Path.Combine(dir, "model.json"))) FullBatch.Verify(dir);
            else MockBatch.Verify(dir);
        }
        else if (args is ["flybrain", "verify", "--run", var batchPath, "--recompute"])
        {
            if (File.Exists(Path.Combine(batchPath, "frozen.json"))) TrainedBatch.Verify(batchPath, Directory.GetCurrentDirectory());
            else FullBatch.Verify(batchPath, Directory.GetCurrentDirectory());
        }
        else if (args is ["flybrain", "validate" or "evaluate", "--model", var candidate])
            TrainedBatch.Run(Directory.GetCurrentDirectory(), candidate, args[1] == "validate" ? "validation" : "native");
        else if (args is ["flybrain", "evaluate", "--model", var frozen, "--engine", "chrono", "--native", var native])
            TrainedBatch.Run(Directory.GetCurrentDirectory(), frozen, "chrono", native);
        else if (args is ["flybrain", "controls", "--model", var fit, "--native", var first, "--chrono", var second])
            B1Controls.Run(Directory.GetCurrentDirectory(), first, second, fit);
        else if (args is ["flybrain", "controls", "--verify", var record, "--native", var n, "--chrono", var c])
            B1Controls.Run(Directory.GetCurrentDirectory(), n, c, null, record);
        else if (args is ["flybrain", "train", "--plan", "train-v1"]) TrainPlan.Fit(Directory.GetCurrentDirectory());
        else if (args is ["flybrain", "check", "--backend", "b1", "--run", var evidence])
            B1Checks.Run(evidence);
        else if (args is ["flybrain", "check", "--free"]) FreeChecks.Run(Directory.GetCurrentDirectory());
        else if (args is ["flybrain", "check", "--backend", "full"])
        {
            string root = Directory.GetCurrentDirectory();
            FullChecks.Run(root);
            FullBatch.Run(root);
        }
        else if (args is ["flybrain", "check", "--backend", "mock"] or ["flybrain", "check", "--backend", "mock", "--chrono"])
        {
            string root = Directory.GetCurrentDirectory();
            string batch = MockBatch.Run(root, args.Length == 5);
            MockChecks.Run(root, batch);
        }
        else
        {
            Console.Error.WriteLine("FlyBrain.cmd check --backend full|mock [--chrono] | check --backend b1 --run <batch> | verify --run <directory> [--recompute] | train --plan train-v1 | train --plan rewire-v1 --model <B1> | study --group A|W|B2|feedback | study --verify <batch> | study --report <inputs.json> | validate|evaluate --model <directory> [--engine chrono --native <batch>] | controls --model <directory> --native <batch> --chrono <batch> | demo --backend mock|full|b1 | free | check --free | smoke [--free]");
            Console.Error.WriteLine("FlyBrain.cmd check --attribution <inputs.json> [--graphs]");
            Console.Error.WriteLine(FeedbackDev.Usage);
            Console.Error.WriteLine("FlyBrain.cmd check --coast [--chrono] | coast --verify <batch>");
            Console.Error.WriteLine("FlyBrain.cmd explore check | explore verify <batch>");
            Console.Error.WriteLine("FlyBrain.cmd explore baseline [--verify <batch>]");
            Console.Error.WriteLine("FlyBrain.cmd intent check-input [--write <new-file> | --verify <file>]");
            Console.Error.WriteLine("FlyBrain.cmd vision check");
            Console.Error.WriteLine("FlyBrain.cmd avoid check | avoid neural|regression|holdout|route|bearing|timing|rate <new-dir> <AF-02> | avoid verify|report <batch> [AF-02] | avoid recompute|history|crossing|optics|onset|prefix|sampling|vertical|precision|rates|rate-windows|adaptive <batch> <AF-02> | avoid wait-cost|verify-cost <v6> <AF-02> <cost-dir> | avoid demo|smoke|capture [--teacher|<AF-02>]");
            Console.Error.WriteLine("FlyBrain.cmd pair check | pair verify|report <batch>");
            Console.Error.WriteLine("FlyBrain.cmd companion check | companion verify <batch>");
            Console.Error.WriteLine("FlyBrain.cmd companion signals|roles|dual|layouts|visibility|holdout <new-dir> <AF-02> | companion verify|recompute|sight <batch> <AF-02>");
            Console.Error.WriteLine("FlyBrain.cmd companion turns pilot|duration|matrix|feedback|release|stop-search|delayed|fixed|channels|gaps|coefficients|switch-time|search-readout|search-gaps|search-factors|release-reference|release-timing <AF-02> [--verify <report>]");
            Console.Error.WriteLine("FlyBrain.cmd companion turns recovery <AF-02> <recovery-audit.json> [--verify <report>]");
            Console.Error.WriteLine("FlyBrain.cmd companion search <AF-02> [--verify <report>]");
            Console.Error.WriteLine("FlyBrain.cmd companion stages <AF-02> <dual> <layouts> <holdout> <visibility> [--verify <report>]");
            Console.Error.WriteLine("FlyBrain.cmd companion report <AF-02> <batch> [batch2 ... batch6]");
            Console.Error.WriteLine("FlyBrain.cmd twin check | twin neural <new-dir> <AF-02> | twin verify|report <batch> [AF-02] | twin recompute <batch> <AF-02>");
            Console.Error.WriteLine("FlyBrain.cmd encounter check | encounter neural <new-dir> <AF-02> | encounter verify|report <batch> [AF-02] | encounter recompute <batch> <AF-02>");
            Console.Error.WriteLine("FlyBrain.cmd landmarks check | landmarks neural <new-folder> | landmarks verify|recompute|report <batch>");
            Console.Error.WriteLine("FlyBrain.cmd explore observe [--fast] | explore verify-observation <directory>");
            Console.Error.WriteLine("FlyBrain.cmd coast teacher|verify-teacher <commitment.txt> <traces>");
            Console.Error.WriteLine("FlyBrain.cmd coast train <commitment.txt> <traces> <new-model>");
            Console.Error.WriteLine("FlyBrain.cmd coast demo|smoke|capture|timing <candidate>|--teacher [native|chrono [--after-commit]]");
            Console.Error.WriteLine("FlyBrain.cmd coast verify-game <recording> [<candidate> [--against <CT04-evaluation>]]");
            Console.Error.WriteLine("FlyBrain.cmd coast game-check <candidate> [native|chrono [--after-commit]] | coast verify-game-set <file> <candidate> [--against <CT04-evaluation>]");
            Console.Error.WriteLine("FlyBrain.cmd coast evaluate|verify-evaluation|recompute|audit <model> <private.json> <batch>");
            Console.Error.WriteLine("FlyBrain.cmd coast paired report|verify-report <candidate> <CT08> <CT09> <batch> <report>");
            Console.Error.WriteLine("FlyBrain.cmd coast paired check|run|verify|recompute <candidate> <CT08> <CT09> [batch] [--jobs n]");
            Console.Error.WriteLine("FlyBrain.cmd coast signals reserve <new-reserve> | collect <CT04> <CT08> <commitment.txt> <collection> [--jobs 1..8]");
            Console.Error.WriteLine("FlyBrain.cmd coast signals fit|verify-fit|report|verify <CT04> <controls.json> <commitment.txt> <collection> <fit> [report]");
            Console.Error.WriteLine("FlyBrain.cmd coast controls fit|report|recompute <CT04> <CT05> | coast controls run|verify regression|fresh <CT04> <CT05> [--jobs 1..4]");
            Console.Error.WriteLine(FlightStudy.HoldoutUsage);
            Console.Error.WriteLine("FlyBrain.cmd holdout report <inputs.json> <proof.json> <fit> <batch>");
            Console.Error.WriteLine("FlyBrain.cmd attribution prepare|fly|verify|report <inputs.json> <proof.json> <fit> [--jobs N|run-directory]");
            Environment.ExitCode = 2;
        }
    }
    catch (Exception error)
    {
        Console.Error.WriteLine($"FlyBrain diagnostic failed: {error}");
        Environment.ExitCode = 3;
    }
    return;
}

if (args.FirstOrDefault() is "level" or "level-replay")
{
    try
    {
        if (args is ["level-replay", var path] && !string.IsNullOrWhiteSpace(path)) LevelBatch.Replay(path);
        else if (args[0] == "level" && args.Length <= 2)
            LevelBatch.Run(Directory.GetCurrentDirectory(), args.ElementAtOrDefault(1) ?? "native");
        else throw new ArgumentException("Expected level [native|chrono|both] or level-replay <batch-directory>");
    }
    catch (Exception error)
    {
        Console.Error.WriteLine($"Level baseline failed: {error.Message}");
        Environment.ExitCode = 1;
    }
    return;
}

if (args.FirstOrDefault() == "coast-replay")
{
    try
    {
        if (args.Length != 2 || string.IsNullOrWhiteSpace(args[1]))
            throw new ArgumentException("Expected coast-replay <batch-directory>");
        Console.WriteLine($"{CoastFlights.Replay(args[1])} coastal checks passed from saved records.");
    }
    catch (Exception error) when (error is IOException or InvalidDataException or System.Text.Json.JsonException
        or UnauthorizedAccessException or ArgumentException)
    {
        Console.Error.WriteLine($"Coastal replay failed: {error.Message}");
        Environment.ExitCode = 1;
    }
    return;
}

if (args.FirstOrDefault() is "wind" or "traffic" or "multi")
{
    var mode = args.ElementAtOrDefault(1) switch
    {
        null or "native" => Solver.Native,
        "chrono" => Solver.Chrono,
        "compare" => Solver.Compare,
        _ => throw new ArgumentException($"Expected {args[0]} [native|chrono|compare]")
    };
    var checks = new WindChecks();
    int count = args[0] switch
    {
        "wind" => checks.Run(mode),
        "traffic" => checks.RunTraffic(mode),
        _ => checks.RunMulti(mode)
    };
    Console.WriteLine($"{count} {args[0]} checks passed.");
    return;
}

if (args.Contains("trials"))
{
    using var physics = new Dynamics(Directory.GetCurrentDirectory());
    physics.Select(args.Contains("compare") ? Solver.Compare : args.Contains("chrono") ? Solver.Chrono : Solver.Native);
    var run = new Trials();
    run.Run(physics);
    foreach (var r in run.Results) Console.WriteLine($"{r.Name}　{r.Problem ?? "通过"}　{r.Metric}");
    Console.WriteLine(run.Save(Path.GetFullPath("reports")));
    Environment.ExitCode = run.Passed == Trial.Plan.Length ? 0 : 1;
    return;
}

int passed = 0;
void Check(string name, bool outcome, Flight f)
{
    if (!outcome) throw new Exception($"{name}: t={f.Time:F2} pos={f.Pos}, vel={f.Vel}, sink={f.Sink}, error={f.Failure}");
    Console.WriteLine($"PASS {name}  t={f.Time:F1}s  v={f.Speed:F2}  y={f.Pos.Y:F2}");
    passed++;
}
void Sim(Flight f, float seconds, Func<Flight, Controls>? pilot = null, int hz = 120)
{
    for (int i = 0; i < (int)(seconds * hz) && !f.End; i++) f.Advance(pilot?.Invoke(f) ?? default, 1f / hz);
}
Controls Land(Flight a) => new(0, 0, 0, a.Ground ? -1 : 0, a.Ground);
Controls Takeoff(Flight a)
{
    if (a.Clearance > 10) a.Gear = false;
    return new(a.Speed >= 60 && a.Clearance < 50 ? 1 : 0, 0, 0, 1, false);
}

var trim = Flight.Level();
Sim(trim, 30);
Check("steady trim", Abs(trim.Pos.Y - 600) < 5 && Abs(trim.Speed - 100) < 2, trim);
foreach (int sign in new[] { -1, 1 })
{
    var pitch = Flight.Level(); Sim(pitch, .6f, _ => new(sign, 0, 0, 0, false));
    Check($"pitch {sign}", pitch.Pitch * sign > .03f, pitch);
    var roll = Flight.Level(); Sim(roll, .6f, _ => new(0, sign, 0, 0, false));
    Check($"bank {sign}", roll.Bank * sign > .2f, roll);
    var yaw = Flight.Level(); Sim(yaw, .6f, _ => new(0, 0, sign, 0, false));
    Check($"yaw {sign}", yaw.Nose.X * sign > .03f, yaw);
}
var launch = new Flight(Lesson.Runway);
Sim(launch, 16, Takeoff);
Check("takeoff", launch.Takeoff && !launch.Ground && launch.Failure == "", launch);
var cancel = new Flight(Lesson.Runway);
Sim(cancel, 4, Takeoff);
Sim(cancel, 9, Land);
Check("abort", cancel.Ground && !cancel.Takeoff && !cancel.Landed && cancel.Speed < .5f, cancel);
var broken = new Flight(Lesson.Approach) { Gear = false };
Sim(broken, 30, Land);
Check("gear up", broken.Failure.Contains("起落架") && !broken.Landed, broken);
var miss = new Flight(Lesson.Deck) { Hook = false };
Sim(miss, 23);
Check("missed cable", !miss.Captured && !miss.Landed && miss.Missed, miss);
var climb = new Flight(Lesson.Deck) { Hook = false };
Sim(climb, 17);
Sim(climb, 10, _ => new(1, 0, 0, 1, false));
Check("go around", climb.GoAround && !climb.Landed && climb.Failure == "", climb);
var test = new Flight(Lesson.Approach);
Sim(test, 12);
var branch = test.Copy();
Sim(test, 20, Land); Sim(branch, 20, Land);
Check("checkpoint repeat", test.Landed && test.Pos == branch.Pos && test.Att == branch.Att && test.Score == branch.Score, test);
foreach (int hz in new[] { 60, 120, 240 })
{
    var land = new Flight(Lesson.Approach);
    Sim(land, 35, Land, hz);
    Check($"landing {hz}", land.Landed && land.Score > 75 && Abs(land.Pos.Z - 590) < 10, land);
    var deck = new Flight(Lesson.Deck);
    Sim(deck, 30, Land, hz);
    Check($"deck {hz}", deck.Captured && deck.Landed && deck.RelativeSpeed < .6f && deck.Speed > 11, deck);
    var demo = new Flight(Lesson.Cobra);
    Sim(demo, 3.2f, null, hz);
    Check($"cobra entry {hz}", demo.Peak / Flight.Rad is > 90 and < 120 && demo.Speed < 90, demo);
    Sim(demo, 5, null, hz);
    Check($"cobra exit {hz}", Abs(demo.Vel.Y) < 1 && Abs(demo.Pos.X) < .01f && Abs(demo.Alpha) < .19f, demo);
}
var surface = Surface.Deck(0);
var point = surface.Center + new Vector3(0, 0, -100);
Check("pitching deck point velocity", Abs(surface.At(point).Y - 1.07f) < .001f, trim);

var trials = new Trials();
trials.Run();
foreach (var item in trials.Results)
{
    Console.WriteLine($"{item.Name} {item.Problem} {item.Metric}");
    Check(item.Name, item.Problem == null, item.Samples[^1]);
}
foreach (int hz in new[] { 60, 240 })
{
    foreach (var plan in Trial.Plan)
    {
        var f = plan.Start();
        for (int i = 0; i < hz * 270 && !f.Auto.Done && !f.End; i++) f.Advance(default, 1f / hz);
        Check($"AI {hz} Hz {plan.Name}", plan.Reject(f) == null, f);
    }
}
var circuit = Trial.Plan[0].Start();
Sim(circuit, 43);
var resumed = circuit.Copy();
Sim(circuit, 145); Sim(resumed, 145);
Check("AI snapshot", circuit.Landed && resumed.Landed && circuit.Pos == resumed.Pos && resumed.Auto.TurnedIn, circuit);
var offset = new Trial("left crosswind", Lesson.Approach, -36, -5);
var corrective = offset.Start();
Sim(corrective, 35);
Check("opposite crosswind", offset.Reject(corrective) == null && Abs(corrective.Pos.X) < 3, corrective);
var unstable = new Trial("unstable", Lesson.Approach, ExpectClimb: true);
var escape = unstable.Start(); escape.Pos = new(58, 18, 1130);
for (int i = 0; i < 3000 && !escape.Auto.Done; i++) escape.Advance(default);
Check("reject unstable approach", unstable.Reject(escape) == null, escape);
Check("no false pass", Trial.Plan[2].Reject(escape) != null, escape);
passed += new LevelChecks().Run(args.Contains("integration"));
passed += new WindChecks().Run(args.Contains("integration") ? [Solver.Native, Solver.Chrono, Solver.Compare] : [Solver.Native]);
passed += new WindChecks().RunTraffic(args.Contains("integration") ? [Solver.Native, Solver.Chrono, Solver.Compare] : [Solver.Native]);
passed += new WindChecks().RunMulti(args.Contains("integration") ? [Solver.Native, Solver.Chrono, Solver.Compare] : [Solver.Native]);
passed += new CoastChecks().Run(args.Contains("integration"));
passed += ExplorationBatch.Checks(Directory.GetCurrentDirectory());
passed += ExplorationBaseline.Checks();
passed += ExplorationBatch.LandmarkChecks(Directory.GetCurrentDirectory());
passed += VisionChecks.Run();
passed += ExplorationBatch.AvoidanceChecks(Directory.GetCurrentDirectory());
passed += PairBatch.Checks(Directory.GetCurrentDirectory());
passed += EncounterBatch.Checks(Directory.GetCurrentDirectory());
passed += TwinBatch.Checks(Directory.GetCurrentDirectory());
passed += CompanionBatch.Checks(Directory.GetCurrentDirectory());
if (args.Contains("integration"))
{
    using var dynamics = new Dynamics(Directory.GetCurrentDirectory());
    dynamics.Select(Solver.Chrono);
    Flight StartRoll()
    {
        var f = Trial.Plan[0].Start();
        dynamics.Bind(f);
        for (int i = 0; i < 12; i++) dynamics.Step(f, default);
        return f;
    }
    var cleanRoll = StartRoll();
    var settling = new Flight(Lesson.Runway);
    dynamics.Bind(settling);
    for (int i = 0; i < 240; i++) dynamics.Step(settling, default);
    Check("Chrono loads balance gravity", settling.Contacts == 3 && Abs(settling.Travel.Y - 9.81f / 180) < .002f && settling.Speed < .01f, settling);
    var belly = new Flight(Lesson.Approach) { Gear = false };
    dynamics.Bind(belly);
    for (int i = 0; i < 3600 && !belly.End; i++) dynamics.Step(belly, default);
    Check("Chrono gear retracted", belly.Failure.Contains("起落架") && !belly.Landed, belly);
    var deck = Trial.Plan[2].Start();
    dynamics.Bind(deck);
    for (int i = 0; i < 1200; i++) dynamics.Step(deck, default);
    var fork = deck.Copy();
    for (int i = 0; i < 1500 && !deck.End; i++) dynamics.Step(deck, default);
    dynamics.Bind(fork, true);
    for (int i = 0; i < 1500 && !fork.End; i++) dynamics.Step(fork, default);
    Check("Chrono deck checkpoint", fork.Captured && fork.Landed && deck.Landed && fork.Score == deck.Score && (fork.Pos - deck.Pos).Length() < .1f, fork);
    var repeatedRoll = StartRoll();
    Check("isolate solver state between lessons", cleanRoll.Pos == repeatedRoll.Pos &&
        cleanRoll.Travel == repeatedRoll.Travel && cleanRoll.Vel == repeatedRoll.Vel, repeatedRoll);
    dynamics.Select(Solver.Compare);
    foreach (var plan in Trial.Plan)
    {
        var f = plan.Start();
        dynamics.Bind(f);
        var initial = f.Copy();
        while (!f.Auto.Done && !f.End)
        {
            bool frozen = f.Reference!.End;
            dynamics.Step(f, default);
            if (!frozen && (f.Reference.Input != f.Input || f.Reference.Gear != f.Gear || f.Reference.Hook != f.Hook ||
                f.Reference.Time != f.Time)) throw new Exception("Comparison input or time mismatch");
        }
        Check($"Compare {plan.Name}", plan.Reject(f) == null && initial.Reference!.Time == 0 && (f.Reference!.Pos - f.Pos).Length() > .001f, f);
    }
    var cross = Trial.Plan[1].Start();
    dynamics.Bind(cross);
    var independent = Trial.Plan[1].Start();
    independent.Auto = default;
    for (int i = 0; i < 1000; i++)
    {
        dynamics.Step(cross, default);
        independent.Advance(cross.Input);
    }
    Check("native shadow follows actual commands", independent.Pos == cross.Reference!.Pos && independent.Att == cross.Reference.Att, cross);
}
Console.WriteLine($"{passed} checks passed.");
