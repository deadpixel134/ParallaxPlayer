namespace ParallaxPlayer;

// Wall times are milliseconds on the render thread's monotonic clock.
internal sealed class ComfortBudget
{
    internal enum Mode { Active, Releasing, Cooling, Veto }
    internal Mode State { get; private set; }
    internal bool Probe => State == Mode.Cooling;
    double nextProbe, releaseUntil, queueFullSince=double.NaN;
    int quiet, healthy;

    internal void ResetContent()
    {
        quiet = 0;
        if (State == Mode.Veto) State = Mode.Active;
    }

    internal void Cool(double now)
    {
        State = Mode.Cooling;
        nextProbe = now + 200;
        healthy = quiet = 0;
    }

    internal bool Admit(double now, int pending, double oldestMs)
    {
        // At most one previous analysis can be outstanding when issuing new work.
        if (pending > 0 && oldestMs > 34)
        {
            Cool(now);
            return false;
        }
        if (pending >= 2)
        {
            // Two writes can arrive in a single decoder burst. Refuse both backlog and
            // stale-map reuse immediately, but only extend the outage for a lasting queue.
            if (double.IsNaN(queueFullSince)) queueFullSince = now;
            if (oldestMs > 16 || now - queueFullSince >= 8) Cool(now);
            return false;
        }
        queueFullSince = double.NaN;
        if (State == Mode.Releasing && now >= releaseUntil) Cool(now);
        if (State is Mode.Active or Mode.Releasing) return true;
        if (now < nextProbe || pending > 0) return false;
        // The first content probe follows an 80 ms debounce. Persistent veto also
        // skips source updates on lower frame-rate material (e.g. 10 fps).
        nextProbe = now + (Probe ? 200 : 160);
        return true;
    }

    internal void Observe(double now, double cpu, double gpu, bool probe, bool neutral)
    {
        if (!double.IsFinite(cpu) || !double.IsFinite(gpu) || cpu < 0 || gpu < 0 ||
            cpu > 3 || gpu > 3)
        {
            Cool(now);
            return;
        }
        if (State == Mode.Cooling)
        {
            if (probe && cpu <= .8 && gpu <= .8)
            {
                if (++healthy >= 2) State = Mode.Active;
            }
            else if (probe) healthy = 0;
            return;
        }
        if (cpu > 1 || gpu > 1)
        {
            if (State != Mode.Releasing) releaseUntil = now + 90;
            State = Mode.Releasing;
            healthy = quiet = 0;
            return;
        }
        if (State == Mode.Releasing)
        {
            // An isolated high sample has already reduced the verified gain. Resume
            // the upward slew only after three consecutive measurements with headroom.
            healthy = cpu <= .8 && gpu <= .8 ? healthy + 1 : 0;
            if (healthy >= 3) { State = Mode.Active; healthy = 0; }
            return;
        }
        quiet = neutral ? Math.Min(quiet + 1, 3) : 0;
        if (quiet == 3 && State != Mode.Veto)
        {
            State = Mode.Veto;
            nextProbe = now + 80;
        }
        else if (!neutral) State = Mode.Active;
    }
}
