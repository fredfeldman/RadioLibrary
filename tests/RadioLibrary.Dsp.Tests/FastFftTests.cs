using System.Numerics;

namespace RadioLibrary.Dsp.Tests;

public class FastFftTests
{
    [Fact]
    public void Is_the_same_as_the_exact_one()
    {
        var random = new Random(1);
        for (int size = 2; size <= 16384; size *= 2)
        {
            var data = Enumerable.Range(0, size).Select(_ => new Complex(random.NextDouble() - 0.5, random.NextDouble() - 0.5)).ToArray();
            float[] i = [.. data.Select(z => (float)z.Real)], q = [.. data.Select(z => (float)z.Imaginary)];
            new Fft(size).Transform(data);
            new FastFft(size).Transform(i, q);
            double off = Enumerable.Range(0, size).Max(n => (data[n] - new Complex(i[n], q[n])).Magnitude);
            Assert.True(off < 1e-6 * Math.Sqrt(size) * Math.Log2(2 * size), $"{size}: {off}");
        }
    }
}
