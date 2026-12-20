namespace Tex1Tool;

// A sample is a tuple of colors at one position across all views of an index map.
// Median cut partitions the joint space, so every view gets the same output indices.
public static class Quantizer
{
    public record Output(byte[] Indices, uint[][] Banks, int Unique);
    sealed class Sample(int position)
    {
        public int Position = position, Weight;
        public byte Index;
    }
    sealed class TupleComparer(uint[][] views) : IEqualityComparer<int>
    {
        public bool Equals(int x, int y)
        {
            foreach (var v in views) if (v[x] != v[y]) return false;
            return true;
        }
        public int GetHashCode(int x)
        {
            uint h = 2166136261;
            foreach (var v in views) h = unchecked((h ^ v[x]) * 16777619);
            return (int)(h ^ (h >> 16));
        }
    }
    static int Component(uint[][] v, int pos, int axis) => (byte)(v[axis / 4][pos] >> (8 * (axis % 4)));
    sealed class Box
    {
        public List<Sample> Points;
        public int Axis, Count;
        public double Score;
        public Box(List<Sample> points, uint[][] views)
        {
            Points = points;
            Count = points.Sum(s => s.Weight);
            if (points.Count < 2) return;
            for (int a = 0; a < views.Length * 4; a++)
            {
                long sum = 0, square = 0;
                foreach (var sample in points)
                {
                    long x = Component(views, sample.Position, a);
                    sum += x * sample.Weight;
                    square += x * x * sample.Weight;
                }
                double variance = (square - (double)sum * sum / Count) * (a % 4 == 3 ? 1.6 : 1);
                if (variance > Score) { Score = variance; Axis = a; }
            }
        }
        public int Split(uint[][] views)
        {
            Points.Sort((a, b) => Component(views, a.Position, Axis).CompareTo(Component(views, b.Position, Axis)));
            int i = 0, weight = 0;
            while (i < Points.Count - 1 && weight * 2 < Count) weight += Points[i++].Weight;
            return Math.Max(i, 1);
        }
    }
    public static Output Fit(uint[][] views, int capacity, bool exact)
    {
        int n = views[0].Length;
        var hist = new Dictionary<int, Sample>(new TupleComparer(views));
        var samples = new Sample[n];
        for (int i = 0; i < n; i++)
        {
            if (!hist.TryGetValue(i, out var entry)) hist[i] = entry = new(i);
            entry.Weight++;
            samples[i] = entry;
        }
        if (hist.Count > capacity && exact)
            throw new InvalidDataException($"{hist.Count:N0} distinct color combinations need {capacity} slots. Enable quantization or use a higher-capacity format.");
        var banks = views.Select(_ => new uint[capacity]).ToArray();
        if (hist.Count <= capacity)
        {
            int j = 0;
            foreach (var entry in hist.Values)
            {
                entry.Index = (byte)j;
                for (int v = 0; v < views.Length; v++) banks[v][j] = views[v][entry.Position];
                j++;
            }
        }
        else
        {
            var boxes = new List<Box> { new(hist.Values.ToList(), views) };
            while (boxes.Count < capacity)
            {
                var b = boxes.MaxBy(b => b.Score)!;
                if (b.Points.Count < 2) break;
                int divide = b.Split(views);
                boxes.Remove(b);
                boxes.Add(new(b.Points.GetRange(0, divide), views));
                boxes.Add(new(b.Points.GetRange(divide, b.Points.Count - divide), views));
            }
            for (int j = 0; j < boxes.Count; j++)
            {
                var box = boxes[j];
                foreach (var sample in box.Points) sample.Index = (byte)j;
                for (int a = 0; a < views.Length * 4; a++)
                {
                    long sum = 0;
                    foreach (var s in box.Points) sum += (long)Component(views, s.Position, a) * s.Weight;
                    banks[a / 4][j] |= (uint)((sum + box.Count / 2) / box.Count) << (8 * (a % 4));
                }
            }
        }
        return new(samples.Select(s => s.Index).ToArray(), banks, hist.Count);
    }
}
