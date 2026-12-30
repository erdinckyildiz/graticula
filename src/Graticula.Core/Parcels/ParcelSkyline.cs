using System;
using System.Collections.Generic;
using System.Linq;

namespace Graticula.Parcels;

/// <summary>
/// A symmetric matrix of which each row keeps what lies between its first entry and the diagonal. The numbering keeps rows short, so
/// a network of thousands of points is solved in memory, and the part of the inverse the statistics need has the same shape.
/// </summary>
internal sealed class ParcelSkyline
{
    private readonly int[] _first;
    private readonly double[][] _rows;

    /// <summary>A matrix of zeros.</summary>
    /// <param name="first">For each row, the first column it may have an entry in.</param>
    public ParcelSkyline(int[] first)
    {
        _first = first;
        _rows = [.. first.Select((f, i) => new double[i - f + 1])];
    }

    /// <summary>How many numbers a matrix with these rows keeps.</summary>
    /// <param name="first">The first column of each row.</param>
    /// <returns>It.</returns>
    public static long Size(int[] first) => first.Select((f, i) => (long)(i - f + 1)).Sum();

    /// <summary>An entry; one outside the shape is zero.</summary>
    /// <param name="i">The row.</param>
    /// <param name="j">The column.</param>
    /// <returns>It.</returns>
    public double this[int i, int j]
    {
        get
        {
            (int row, int column) = i >= j ? (i, j) : (j, i);
            return column < _first[row] ? 0 : _rows[row][column - _first[row]];
        }
    }

    /// <summary>Adds to an entry of the lower half; the upper is the same.</summary>
    /// <param name="i">The row.</param>
    /// <param name="j">The column.</param>
    /// <param name="value">What to add.</param>
    public void Add(int i, int j, double value)
    {
        if (i >= j)
        {
            _rows[i][j - _first[i]] += value;
        }
    }

    /// <summary>Turns the matrix into its factors L and D, in place.</summary>
    /// <returns>Whether it could: false for a matrix that does not settle every unknown.</returns>
    public bool Factor()
    {
        for (int i = 0; i < _rows.Length; i++)
        {
            double[] row = _rows[i];
            int from = _first[i];

            for (int j = from; j < i; j++)
            {
                double[] other = _rows[j];
                int begin = Math.Max(from, _first[j]);
                double sum = 0;

                for (int k = begin; k < j; k++)
                {
                    sum += row[k - from] * other[k - _first[j]];
                }

                row[j - from] -= sum;
            }

            double diagonal = row[^1];

            for (int j = from; j < i; j++)
            {
                double scaled = row[j - from] / _rows[j][^1];
                diagonal -= scaled * row[j - from];
                row[j - from] = scaled;
            }

            if (!(diagonal > 0) || double.IsInfinity(diagonal))
            {
                return false;
            }

            row[^1] = diagonal;
        }

        return true;
    }

    /// <summary>Solves for a right side, after <see cref="Factor"/>.</summary>
    /// <param name="right">The right side, which becomes the answer.</param>
    public void Solve(double[] right)
    {
        for (int i = 0; i < _rows.Length; i++)
        {
            for (int j = _first[i]; j < i; j++)
            {
                right[i] -= _rows[i][j - _first[i]] * right[j];
            }
        }

        for (int i = _rows.Length - 1; i >= 0; i--)
        {
            right[i] /= _rows[i][^1];
        }

        for (int i = _rows.Length - 1; i >= 0; i--)
        {
            for (int j = _first[i]; j < i; j++)
            {
                right[j] -= _rows[i][j - _first[i]] * right[i];
            }
        }
    }

    /// <summary>The part of the inverse that has the shape of the matrix, after <see cref="Factor"/>.</summary>
    /// <returns>It.</returns>
    public ParcelSkyline Inverse()
    {
        ParcelSkyline inverse = new(_first);
        List<int>[] below = [.. _rows.Select(_ => new List<int>())];

        for (int k = 0; k < _rows.Length; k++)
        {
            for (int j = _first[k]; j < k; j++)
            {
                below[j].Add(k);
            }
        }

        for (int i = _rows.Length - 1; i >= 0; i--)
        {
            List<int> rows = below[i];

            foreach (int j in rows)
            {
                double sum = 0;

                foreach (int k in rows)
                {
                    sum += _rows[k][i - _first[k]] * inverse[k, j];
                }

                inverse._rows[j][i - _first[j]] = -sum;
            }

            double own = 1 / _rows[i][^1];

            foreach (int k in rows)
            {
                own -= _rows[k][i - _first[k]] * inverse._rows[k][i - _first[k]];
            }

            inverse._rows[i][^1] = own;
        }

        return inverse;
    }

    /// <summary>A numbering that keeps what is joined near together, after Cuthill and McKee.</summary>
    /// <param name="joined">For each node, those it is joined to.</param>
    /// <returns>The place of each node.</returns>
    public static int[] Order(IReadOnlyList<IReadOnlyCollection<int>> joined)
    {
        int[] place = [.. Enumerable.Repeat(-1, joined.Count)];
        int next = joined.Count;

        foreach (int seed in Enumerable.Range(0, joined.Count).OrderBy(i => joined[i].Count).ToArray())
        {
            if (place[seed] >= 0)
            {
                continue;
            }

            // Begin at an end of the network: the farthest from where one happens to stand, twice.
            List<int> order = Walk(Walk(Walk(seed)[^1])[^1]);

            foreach (int node in order)
            {
                place[node] = --next;
            }
        }

        return place;

        List<int> Walk(int from)
        {
            List<int> order = [from];
            HashSet<int> seen = [from];

            for (int i = 0; i < order.Count; i++)
            {
                foreach (int other in joined[order[i]].Where(seen.Add).OrderBy(o => joined[o].Count).ToArray())
                {
                    order.Add(other);
                }
            }

            return order;
        }
    }
}
