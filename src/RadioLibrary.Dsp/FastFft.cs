using System.Numerics;
using System.Runtime.InteropServices;
using System.Runtime.Intrinsics;

namespace RadioLibrary.Dsp;

/// <summary>
/// The transform of <see cref="Fft"/> in single precision, several times as fast: for one that runs some ten thousand times a second.
/// </summary>
/// <remarks>After Stockham: each step also sorts, so that all lies in a row and can be calculated by vectors.</remarks>
internal sealed class FastFft
{
    private readonly int _size;
    // For each step, by half as many pairs as there are samples
    private readonly float[][] _cos, _sin;
    private readonly float[] _sumI, _sumQ, _restI, _restQ;

    /// <param name="size">A power of two, and at least 2.</param>
    public FastFft(int size)
    {
        _size = size;
        int steps = BitOperations.Log2((uint)size), half = size / 2;
        (_cos, _sin) = (new float[steps][], new float[steps][]);
        for (int step = 0; step < steps; step++)
        {
            (_cos[step], _sin[step]) = (new float[half], new float[half]);
            for (int n = 0; n < half; n++)
            {
                double angle = -2 * Math.PI * (n >> step << step) / size;
                (_cos[step][n], _sin[step][n]) = ((float)Math.Cos(angle), (float)Math.Sin(angle));
            }
        }
        (_sumI, _sumQ, _restI, _restQ) = (new float[half], new float[half], new float[half], new float[half]);
    }

    /// <summary>Transforms in place.</summary>
    public void Transform(Span<float> i, Span<float> q)
    {
        int half = _size / 2;
        for (int step = 0; step < _cos.Length; step++)
        {
            Pairs(i[..half], i[half..], q[..half], q[half..], _cos[step], _sin[step]);
            Mix(_sumI, _restI, i, 1 << step);
            Mix(_sumQ, _restQ, q, 1 << step);
        }
    }

    /// <summary>The sum of each pair, and the turned difference.</summary>
    private void Pairs(ReadOnlySpan<float> ai, ReadOnlySpan<float> bi, ReadOnlySpan<float> aq, ReadOnlySpan<float> bq, ReadOnlySpan<float> cos, ReadOnlySpan<float> sin)
    {
        var vai = MemoryMarshal.Cast<float, Vector<float>>(ai);
        var vbi = MemoryMarshal.Cast<float, Vector<float>>(bi);
        var vaq = MemoryMarshal.Cast<float, Vector<float>>(aq);
        var vbq = MemoryMarshal.Cast<float, Vector<float>>(bq);
        var vc = MemoryMarshal.Cast<float, Vector<float>>(cos);
        var vs = MemoryMarshal.Cast<float, Vector<float>>(sin);
        var si = MemoryMarshal.Cast<float, Vector<float>>(_sumI.AsSpan());
        var sq = MemoryMarshal.Cast<float, Vector<float>>(_sumQ.AsSpan());
        var ri = MemoryMarshal.Cast<float, Vector<float>>(_restI.AsSpan());
        var rq = MemoryMarshal.Cast<float, Vector<float>>(_restQ.AsSpan());
        for (int n = 0; n < vai.Length; n++)
        {
            Vector<float> i = vai[n] - vbi[n], q = vaq[n] - vbq[n];
            (si[n], sq[n]) = (vai[n] + vbi[n], vaq[n] + vbq[n]);
            (ri[n], rq[n]) = (i * vc[n] - q * vs[n], i * vs[n] + q * vc[n]);
        }
        for (int n = vai.Length * Vector<float>.Count; n < ai.Length; n++)
        {
            float i = ai[n] - bi[n], q = aq[n] - bq[n];
            (_sumI[n], _sumQ[n]) = (ai[n] + bi[n], aq[n] + bq[n]);
            (_restI[n], _restQ[n]) = (i * cos[n] - q * sin[n], i * sin[n] + q * cos[n]);
        }
    }

    /// <summary>Pieces of both, in turn.</summary>
    private static void Mix(float[] a, float[] b, Span<float> output, int length)
    {
        switch (length)
        {
            case 1: Mix<float>(a, b, output); break;
            case 2: Mix(MemoryMarshal.Cast<float, long>(a), MemoryMarshal.Cast<float, long>(b), MemoryMarshal.Cast<float, long>(output)); break;
            case 4: Mix(MemoryMarshal.Cast<float, Vector128<float>>(a), MemoryMarshal.Cast<float, Vector128<float>>(b), MemoryMarshal.Cast<float, Vector128<float>>(output)); break;
            case 8: Mix(MemoryMarshal.Cast<float, Vector256<float>>(a), MemoryMarshal.Cast<float, Vector256<float>>(b), MemoryMarshal.Cast<float, Vector256<float>>(output)); break;
            default:
                for (int from = 0; from < a.Length; from += length)
                {
                    a.AsSpan(from, length).CopyTo(output[(2 * from)..]);
                    b.AsSpan(from, length).CopyTo(output[(2 * from + length)..]);
                }
                break;
        }
    }

    private static void Mix<T>(ReadOnlySpan<T> a, ReadOnlySpan<T> b, Span<T> output)
    {
        b = b[..a.Length];
        for (int n = 0; n < a.Length; n++) (output[2 * n], output[2 * n + 1]) = (a[n], b[n]);
    }
}
