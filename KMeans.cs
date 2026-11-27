using System;
using System.Linq;

namespace I16xaNeRadar;

/// <summary>Groups cells into a given number of clusters.</summary>
public static class KMeans
{
    public static int[] Cluster(Vector2d[] data, int clusterCount)
    {
        if (clusterCount >= data.Length) return Enumerable.Range(0, data.Length).ToArray();
        var assignments = new int[data.Length];
        if (clusterCount <= 1) return assignments;

        var centres = new Vector2d[clusterCount];
        var sizes = new int[clusterCount];
        var nearest = new double[data.Length];
        Array.Fill(nearest, double.PositiveInfinity);
        var seed = 0;
        var seeded = new bool[data.Length];
        for (var cluster = 0; cluster < clusterCount; cluster++)
        {
            var centre = data[seed];
            seeded[seed] = true;
            assignments[seed] = cluster;
            var farthest = -1.0;
            for (var i = 0; i < data.Length; i++)
            {
                if (seeded[i]) continue;
                var distance = (data[i] - centre).LengthSquared;
                if (distance < nearest[i])
                {
                    nearest[i] = distance;
                    assignments[i] = cluster;
                }

                if (nearest[i] <= farthest) continue;
                farthest = nearest[i];
                seed = i;
            }
        }

        for (var iteration = 0; iteration < data.Length * 10L; iteration++)
        {
            Array.Clear(centres);
            Array.Clear(sizes);
            for (var i = 0; i < data.Length; i++)
            {
                centres[assignments[i]] += data[i];
                sizes[assignments[i]]++;
            }

            for (var i = 0; i < clusterCount; i++) centres[i] /= sizes[i];

            var moved = false;
            for (var i = 0; i < data.Length; i++)
            {
                var current = assignments[i];
                if (sizes[current] <= 1) continue;
                var best = current;
                var bestDistance = (data[i] - centres[current]).LengthSquared;
                for (var j = 0; j < clusterCount; j++)
                {
                    var distance = (data[i] - centres[j]).LengthSquared;
                    if (distance >= bestDistance) continue;
                    best = j;
                    bestDistance = distance;
                }

                if (best == current) continue;
                sizes[current]--;
                sizes[best]++;
                assignments[i] = best;
                moved = true;
            }

            if (!moved) break;
        }

        return assignments;
    }
}

public readonly record struct Vector2d(double X, double Y)
{
    public double LengthSquared => X * X + Y * Y;

    public static Vector2d operator -(Vector2d a, Vector2d b) => new(a.X - b.X, a.Y - b.Y);
    public static Vector2d operator +(Vector2d a, Vector2d b) => new(a.X + b.X, a.Y + b.Y);
    public static Vector2d operator /(Vector2d v, double d) => new(v.X / d, v.Y / d);
}
