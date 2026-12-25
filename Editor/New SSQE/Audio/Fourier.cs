using System.Numerics;

namespace New_SSQE.Audio
{
    internal static class Fourier
    {
        // In-place iterative radix-2 FFT, the length must be a power of two
        public static void Transform(Complex[] data)
        {
            int n = data.Length;

            for (int i = 1, j = 0; i < n; i++)
            {
                int bit = n >> 1;
                for (; (j & bit) != 0; bit >>= 1)
                    j ^= bit;
                j ^= bit;

                if (i < j)
                    (data[i], data[j]) = (data[j], data[i]);
            }

            for (int len = 2; len <= n; len <<= 1)
            {
                double angle = -2 * Math.PI / len;
                Complex step = new(Math.Cos(angle), Math.Sin(angle));

                for (int i = 0; i < n; i += len)
                {
                    Complex w = Complex.One;

                    for (int k = 0; k < len / 2; k++)
                    {
                        Complex even = data[i + k];
                        Complex odd = data[i + k + len / 2] * w;

                        data[i + k] = even + odd;
                        data[i + k + len / 2] = even - odd;
                        w *= step;
                    }
                }
            }
        }
    }
}
