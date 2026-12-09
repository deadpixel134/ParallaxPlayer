using ParallaxPlayer;

public sealed class ProbeEstimator : IComfortEstimator
{
    // Force the two output states without making a claim about real corrections.
    public ComfortEstimate Estimate(GrayEyePair frame) =>
        frame.Timestamp < 5 ? default : new(.01f, -.01f, .9f, 0);

    public void Reset() { }

    public void Dispose() { }
}
