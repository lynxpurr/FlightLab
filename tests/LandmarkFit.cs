using FlightLab;
using static FlightLab.LandmarkControl;

// Only lateral (mirror-odd) channels are eligible for the two linear readouts.
// No bias, labels, world coordinates or experiment IDs are features.
sealed record LandmarkFit(double[] Roll, double[] Yaw)
{
    public const double Ridge = 1;
    const int Width = 5;

    public Steering FromCounts(int[] counts) => Continuous(Differences(counts));

    public Steering Continuous(double[] features)
    {
        double roll = 0, yaw = 0;
        for (int i = 0; i < Width; i++)
        {
            roll += Roll[i] * features[i];
            yaw += Yaw[i] * features[i];
        }
        return new(roll, yaw);
    }

    internal sealed class Examples
    {
        readonly double[,] normal = new double[Width, Width + 2];
        public int Count { get; private set; }

        public void Add(double[] x, Controls target)
        {
            Count++;
            for (int i = 0; i < Width; i++)
            {
                for (int j = 0; j < Width; j++) normal[i, j] += x[i] * x[j];
                normal[i, Width] += x[i] * target.Roll;
                normal[i, Width + 1] += x[i] * target.Yaw;
            }
        }

        public LandmarkFit Freeze()
        {
            // Positive ridge keeps the five normal equations positive definite.
            var a = (double[,])normal.Clone();
            for (int i = 0; i < Width; i++) a[i, i] += Ridge;
            for (int i = 0; i < Width; i++)
            {
                double pivot = a[i, i];
                if (!(pivot > 0)) throw new InvalidDataException("Singular AF-02 fit");
                for (int k = i; k < Width + 2; k++) a[i, k] /= pivot;
                for (int j = 0; j < Width; j++)
                {
                    if (i == j) continue;
                    double factor = a[j, i];
                    for (int k = i; k < Width + 2; k++) a[j, k] -= factor * a[i, k];
                }
            }
            double[] Column(int col) => Enumerable.Range(0, Width).Select(i => a[i, col]).ToArray();
            return new(Column(Width), Column(Width + 1));
        }
    }
}
