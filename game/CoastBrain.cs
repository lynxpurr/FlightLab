using Godot;

namespace FlightLab;

public partial class Field
{
    bool coastDemo, coastAfterCommit;
    string? coastModel;
    Solver coastSolver;
    CoastGameRun? coastRun;
    Action<int, Controls>? coastDecisionProbe;
    bool coastFault;
    readonly List<Task<CoastGameRecord>> retiredCoast = new();
    string coastLabel = "";
    string coastStatus = "";

    void LaunchCoast(bool smoke, bool matrix, bool capture)
    {
        coastDemo = true;
        coastAfterCommit = OS.GetCmdlineUserArgs().Contains("--after-commit");
        var path = System.Environment.GetEnvironmentVariable("FLIGHTLAB_COAST_MODEL");
        coastModel = path == "--teacher" ? null : path ?? "";
        coastSolver = System.Environment.GetEnvironmentVariable("FLIGHTLAB_COAST_ENGINE") switch
        {
            "chrono" => Solver.Chrono,
            _ => Solver.Native
        };
        if (!smoke && OS.GetCmdlineUserArgs().Contains("--coast-timing"))
        {
            TimeCoast();
            return;
        }
        StartCoast(matrix ? "S1" : "S5");
        if (smoke) CoastSmoke(matrix, capture);
        else StartSound();
    }

    void StartCoastPilot(CoastJudge judge)
    {
        StopCoastPilot("Reset");
        CoastGameRun? run = null;
        try
        {
            physics.Select(coastSolver);
            run = new CoastGameRun(ProjectSettings.GlobalizePath("res://"), physics, judge, coastModel,
                coastDecisionProbe, coastTiming?.Clock) { AfterCommit = coastAfterCommit };
            LoadFlight(run.Session.Plane, bound: true, course: judge);
            coastRun = run;
            coastLabel = run.Policy == "R" ? "规则教师 R" : run.Registered ? "Coast-B0" : "Coast-B0 · 复现";
            GetWindow().Title = $"FlightLab | {coastSolver} · {coastLabel}";
            GD.Print("Coast game records: ", run.Folder);
        }
        catch (Exception error)
        {
            if (run != null && coastRun != run) retiredCoast.Add(run.End("Fault"));
            GD.PrintErr("Coastal pilot startup failed: ", error.Message);
            // No fallback policy. A fresh manual preview can be retried after a failed load.
            if (judge.Termination != null) judge = new CoastJudge(judge.Config, judge.CaseId, judge.Seed);
            LoadFlight(Flight.Level(), course: judge);
            coastFault = true;
            coastLabel = "海岸驾驶";
            coastStatus = "启动失败";
            hud.SolverMessage = "海岸驾驶启动失败    R  重试    F  转为手动";
        }
    }

    void StopCoastPilot(string reason, int? branch = null)
    {
        if (coastRun == null) return;
        var run = coastRun;
        coastRun = null;
        retiredCoast.Add(run.End(reason, branch));
    }

    void CollectCoastPilots(bool exit = false)
    {
        if (exit)
        {
            StopCoastPilot("Exit");
            try { Task.WaitAll(retiredCoast.ToArray(), 5000); }
            catch (AggregateException) { /* report individual failures below */ }
        }
        for (int i = retiredCoast.Count - 1; i >= 0; i--)
        {
            var done = retiredCoast[i];
            if (!done.IsCompleted)
            {
                if (exit) GD.PrintErr("Coastal worker cleanup did not finish");
                continue;
            }
            retiredCoast.RemoveAt(i);
            if (done.IsFaulted) GD.PrintErr("Coast log failure: ", done.Exception!.GetBaseException().Message);
            else if (done.Result.End == "CloseFault") GD.PrintErr("Coast close handshake failed");
        }
    }

    void UpdateCoastPilot()
    {
        coastTiming?.Frame();
        CollectCoastPilots();
        if (coastRun is { Closing.IsCompleted: true } run)
        {
            coastStatus = run.Closing.IsCompletedSuccessfully && run.Closing.Result.End == "Complete" ? "结束" : "记录失败";
            StopCoastPilot("Complete");
        }
        hud.CoastEngaged = coastRun != null;
        hud.CoastDriver = coastDemo && coast != null ? coastLabel : "";
        hud.CoastStatus = coastRun == null ? coastStatus :
            coastRun.Closing != null ? "保存中" : !coastRun.Ready.IsCompleted ? "加载中" :
            paused ? "暂停" : "同步";
    }

    void ReleaseCoastPilot()
    {
        StopCoastPilot(replay >= 0 ? "Branch" : "Takeover", replay >= 0 ? coast?.Tick : null);
        coastStatus = "手动 · 不计分";
        coastFault = false;
        hud.SolverMessage = "";
        live.Input = default;
        fast = slow = paused = false;
    }

    bool CoastKey(Key key)
    {
        if (!coastDemo || coast == null) return false;
        if (key == Key.F && !help && replay < 0 && coast.Termination == null)
        {
            ReleaseCoastPilot();
            return true;
        }
        if (coastRun == null) return false;
        if (key is Key.F2 or Key.F3 or Key.F4 or Key.F6) return true;
        if (key is Key.W or Key.S or Key.A or Key.D or Key.Q or Key.E or Key.Space or Key.Ctrl or Key.Shift)
        {
            if (!help && replay < 0 && !paused && coast.Termination == null) ReleaseCoastPilot();
            return true;
        }
        return false;
    }

    void PollCoastPilot()
    {
        var run = coastRun!;
        if (slow && ++tick % 4 != 0) return;
        var probe = coastTiming;
        long start = probe == null ? 0 : System.Diagnostics.Stopwatch.GetTimestamp();
        int before = run.Session.Judge.Tick;
        bool pending = run.Session.Pending != null;
        try
        {
            for (int i = 0; i < (fast ? 4 : 1); i++)
            {
                if (!run.TryStep()) break;
                history.Add(Snapshot());
                if (coast!.Termination != null) break;
                if (run.AfterCommit) run.Session.DispatchAfterCommit();
            }
        }
        catch (Exception error)
        {
            GD.PrintErr("Coast decision failed: ", error.Message);
            StopCoastPilot("Fault");
            live = history[^1].Plane.Copy();
            coast = history[^1].Course!.Copy();
            paused = true;
            coastFault = true;
            fast = slow = false;
            coastStatus = "故障 · 不计分";
            hud.SolverMessage = "驾驶中断    F  手动接管    R  重试";
            try { physics.Bind(live, true); }
            catch (Exception ex) { BridgeError(ex); }
        }
        finally
        {
            probe?.Poll(start, before, pending, run.Session);
        }
    }
}
