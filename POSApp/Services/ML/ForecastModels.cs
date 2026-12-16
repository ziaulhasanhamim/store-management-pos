using System.Buffers;
using System.Numerics.Tensors;

namespace POSApp.Services.ML;

/// <summary>
/// Small gradient-boosted regression tree ensemble (histogram split search, Huber-clipped residuals,
/// row and column subsampling). Written in-process with zero per-node heap allocations inside tree building.
/// </summary>
internal sealed class GradientBoostedTrees
{
    private const float Lambda = 2f;
    private readonly List<Tree> trees = [];
    private float baseScore;

    private sealed class Tree
    {
        public readonly List<int> Feature = [];
        public readonly List<float> Threshold = [];
        public readonly List<int> Left = [];
        public readonly List<int> Right = [];
        public readonly List<float> Value = [];

        public float Predict(float[] x)
        {
            var node = 0;
            while (Feature[node] >= 0)
            {
                node = x[Feature[node]] <= Threshold[node] ? Left[node] : Right[node];
            }
            return Value[node];
        }
    }

    public static GradientBoostedTrees Fit(float[][] x, float[] y, float[] weight, int seed,
        int treeCount = 75, int maxDepth = 3, float learningRate = 0.07f, int minLeaf = 0, int maxBins = 24,
        float huber = 1.2f, float rowSample = 0.8f, float colSample = 0.85f)
    {
        var model = new GradientBoostedTrees();
        var n = x.Length;
        if (n == 0)
        {
            return model;
        }

        var featureCount = x[0].Length;
        var effectiveMinLeaf = minLeaf > 0 ? minLeaf : Math.Clamp(n / 10, 3, 18);
        effectiveMinLeaf = Math.Min(effectiveMinLeaf, Math.Max(2, n / 4));

        var weightSum = 0d;
        var weightedTarget = 0d;
        for (var i = 0; i < n; i++)
        {
            weightSum += weight[i];
            weightedTarget += weight[i] * y[i];
        }
        model.baseScore = weightSum > 0 ? (float)(weightedTarget / weightSum) : 0f;

        if (n < effectiveMinLeaf * 2 || featureCount == 0)
        {
            return model;
        }

        var maxAbsResidual = 0f;
        for (var i = 0; i < n; i++)
        {
            var abs = MathF.Abs(y[i] - model.baseScore);
            if (abs > maxAbsResidual) maxAbsResidual = abs;
        }
        if (maxAbsResidual < 1e-6f)
        {
            return model;
        }

        var edges = new float[featureCount][];
        var binned = new byte[featureCount][];
        var columnScratch = new float[n];
        for (var j = 0; j < featureCount; j++)
        {
            for (var i = 0; i < n; i++) columnScratch[i] = x[i][j];
            edges[j] = BinEdges(columnScratch, maxBins);
            var bins = new byte[n];
            for (var i = 0; i < n; i++) bins[i] = BinOf(columnScratch[i], edges[j]);
            binned[j] = bins;
        }

        var prediction = new float[n];
        Array.Fill(prediction, model.baseScore);
        var gradient = new float[n];
        var random = new Random(seed);
        var rowIndices = new int[n];
        var featureMask = new bool[featureCount];

        // Reusable histogram scratch buffers sized strictly to maxBins + 1 (eliminates per-node heap allocations)
        var histLen = Math.Max(maxBins + 1, 2);
        var histGradient = new double[histLen];
        var histWeight = new double[histLen];
        var histCount = new int[histLen];

        for (var t = 0; t < treeCount; t++)
        {
            var maxRes = 0f;
            for (var i = 0; i < n; i++)
            {
                var diff = y[i] - prediction[i];
                var absDiff = MathF.Abs(diff);
                if (absDiff > maxRes) maxRes = absDiff;
                gradient[i] = Math.Clamp(diff, -huber, huber);
            }
            if (maxRes < 1e-6f) break;

            var rowCount = 0;
            for (var i = 0; i < n; i++)
            {
                if (rowSample >= 1f || random.NextDouble() < rowSample) rowIndices[rowCount++] = i;
            }
            if (rowCount < effectiveMinLeaf * 2) break;

            var activeCols = 0;
            for (var j = 0; j < featureCount; j++)
            {
                var keep = colSample >= 1f || random.NextDouble() < colSample;
                featureMask[j] = keep;
                if (keep) activeCols++;
            }
            if (activeCols == 0)
            {
                featureMask[random.Next(featureCount)] = true;
            }

            var tree = new Tree();
            BuildNode(tree, rowIndices.AsSpan(0, rowCount), 0, binned, edges, featureMask,
                gradient, weight, maxDepth, effectiveMinLeaf, learningRate, histGradient, histWeight, histCount);
            if (tree.Feature.Count == 1 && MathF.Abs(tree.Value[0]) < 1e-7f)
            {
                continue;
            }
            model.trees.Add(tree);
            for (var i = 0; i < n; i++)
            {
                prediction[i] += tree.Predict(x[i]);
            }
        }

        return model;
    }

    public float Predict(float[] x)
    {
        var score = baseScore;
        foreach (var tree in trees) score += tree.Predict(x);
        return score;
    }

    private static int BuildNode(Tree tree, Span<int> rows, int depth, byte[][] binned, float[][] edges, bool[] featureMask,
        float[] gradient, float[] weight, int maxDepth, int minLeaf, float learningRate,
        double[] histGradient, double[] histWeight, int[] histCount)
    {
        var nodeId = tree.Feature.Count;
        tree.Feature.Add(-1);
        tree.Threshold.Add(0f);
        tree.Left.Add(-1);
        tree.Right.Add(-1);

        double totalGradient = 0, totalWeight = 0;
        foreach (var i in rows)
        {
            totalGradient += weight[i] * gradient[i];
            totalWeight += weight[i];
        }
        tree.Value.Add((float)(learningRate * totalGradient / (totalWeight + Lambda)));

        if (depth >= maxDepth || rows.Length < minLeaf * 2)
        {
            return nodeId;
        }

        var bestGain = 1e-7;
        var bestFeature = -1;
        var bestBin = -1;
        var parentScore = totalGradient * totalGradient / (totalWeight + Lambda);

        for (var j = 0; j < binned.Length; j++)
        {
            if (!featureMask[j]) continue;
            var binCount = edges[j].Length + 1;
            if (binCount < 2) continue;
            Array.Clear(histGradient, 0, binCount);
            Array.Clear(histWeight, 0, binCount);
            Array.Clear(histCount, 0, binCount);
            var column = binned[j];
            foreach (var i in rows)
            {
                var b = column[i];
                histGradient[b] += weight[i] * gradient[i];
                histWeight[b] += weight[i];
                histCount[b]++;
            }

            double leftGradient = 0, leftWeight = 0;
            var leftCount = 0;
            for (var b = 0; b < binCount - 1; b++)
            {
                leftGradient += histGradient[b];
                leftWeight += histWeight[b];
                leftCount += histCount[b];
                var rightCount = rows.Length - leftCount;
                if (leftCount < minLeaf || rightCount < minLeaf) continue;
                var rightGradient = totalGradient - leftGradient;
                var rightWeight = totalWeight - leftWeight;
                var gain = leftGradient * leftGradient / (leftWeight + Lambda)
                    + rightGradient * rightGradient / (rightWeight + Lambda) - parentScore;
                if (gain > bestGain)
                {
                    bestGain = gain;
                    bestFeature = j;
                    bestBin = b;
                }
            }
        }

        if (bestFeature < 0)
        {
            return nodeId;
        }

        // In-place Hoare partition of rows Span by bestFeature <= bestBin (zero heap allocations)
        var splitColumn = binned[bestFeature];
        var leftPtr = 0;
        var rightPtr = rows.Length - 1;
        while (leftPtr <= rightPtr)
        {
            if (splitColumn[rows[leftPtr]] <= bestBin)
            {
                leftPtr++;
            }
            else
            {
                (rows[leftPtr], rows[rightPtr]) = (rows[rightPtr], rows[leftPtr]);
                rightPtr--;
            }
        }

        tree.Feature[nodeId] = bestFeature;
        tree.Threshold[nodeId] = edges[bestFeature][bestBin];
        var left = BuildNode(tree, rows[..leftPtr], depth + 1, binned, edges, featureMask,
            gradient, weight, maxDepth, minLeaf, learningRate, histGradient, histWeight, histCount);
        var right = BuildNode(tree, rows[leftPtr..], depth + 1, binned, edges, featureMask,
            gradient, weight, maxDepth, minLeaf, learningRate, histGradient, histWeight, histCount);
        tree.Left[nodeId] = left;
        tree.Right[nodeId] = right;
        return nodeId;
    }

    private static float[] BinEdges(float[] column, int maxBins)
    {
        var sorted = (float[])column.Clone();
        Array.Sort(sorted);
        var distinct = new List<float>();
        foreach (var value in sorted)
        {
            if (distinct.Count == 0 || value > distinct[^1]) distinct.Add(value);
        }
        if (distinct.Count <= 1)
        {
            return [];
        }
        if (distinct.Count <= maxBins)
        {
            var mids = new float[distinct.Count - 1];
            for (var i = 0; i < mids.Length; i++) mids[i] = (distinct[i] + distinct[i + 1]) / 2f;
            return mids;
        }

        var edges = new List<float>(maxBins);
        for (var q = 1; q < maxBins; q++)
        {
            var value = sorted[(int)((long)q * (sorted.Length - 1) / maxBins)];
            if (edges.Count == 0 || value > edges[^1]) edges.Add(value);
        }
        return edges.ToArray();
    }

    private static byte BinOf(float value, float[] edges)
    {
        var lo = 0;
        var hi = edges.Length;
        while (lo < hi)
        {
            var mid = (lo + hi) >> 1;
            if (value <= edges[mid]) hi = mid; else lo = mid + 1;
        }
        return (byte)lo;
    }
}

/// <summary>
/// Two-hidden-layer Deep Residual MLP (Input -&gt; Dense(16, SiLU) -&gt; Dense(8, Tanh) -&gt; Output +
/// linear residual skip connection from Input -&gt; Output) trained with AdamW, cosine LR decay,
/// target standardization, Huber loss, and SIMD TensorPrimitives dot products.
/// </summary>
internal sealed class TinyNeuralNet
{
    private float[] mean = [];
    private float[] scale = [];
    private float yMean;
    private float yScale = 1f;
    private bool isConstant;

    private int inputs;
    private int h1Size;
    private int h2Size;

    private float[] w1 = [];
    private float[] b1 = [];
    private float[] w2 = [];
    private float[] b2 = [];
    private float[] w3 = [];
    private float b3;
    private float[] wSkip = [];

    public static TinyNeuralNet Fit(float[][] x, float[] y, float[] weight, int seed,
        int hidden1 = 16, int hidden2 = 8, int epochs = 65,
        float learningRateMax = 0.01f, float learningRateMin = 0.001f,
        float l2Hidden = 4e-3f, float l2Skip = 1e-3f, float huber = 1.35f)
    {
        var net = new TinyNeuralNet();
        var n = x.Length;
        if (n == 0)
        {
            net.isConstant = true;
            return net;
        }

        var inputs = x[0].Length;
        net.inputs = inputs;
        net.h1Size = hidden1;
        net.h2Size = hidden2;

        double wSum = 0, wySum = 0;
        for (var i = 0; i < n; i++)
        {
            wSum += weight[i];
            wySum += weight[i] * y[i];
        }
        net.yMean = wSum > 0 ? (float)(wySum / wSum) : 0f;

        double wyVar = 0;
        for (var i = 0; i < n; i++)
        {
            var dy = y[i] - net.yMean;
            wyVar += weight[i] * dy * dy;
        }
        var varianceY = wSum > 0 ? wyVar / wSum : 0d;
        if (varianceY < 1e-10 || inputs == 0)
        {
            net.isConstant = true;
            net.yScale = 1f;
            return net;
        }
        net.yScale = (float)Math.Sqrt(varianceY);

        net.mean = new float[inputs];
        net.scale = new float[inputs];
        for (var j = 0; j < inputs; j++)
        {
            double sum = 0, squares = 0;
            for (var i = 0; i < n; i++)
            {
                sum += x[i][j];
                squares += (double)x[i][j] * x[i][j];
            }
            var m = sum / n;
            var variance = Math.Max(0d, squares / n - m * m);
            net.mean[j] = (float)m;
            net.scale[j] = variance > 1e-10 ? (float)Math.Sqrt(variance) : 1f;
        }

        var standardizedX = new float[n][];
        var standardizedY = new float[n];
        for (var i = 0; i < n; i++)
        {
            var row = new float[inputs];
            for (var j = 0; j < inputs; j++) row[j] = (x[i][j] - net.mean[j]) / net.scale[j];
            standardizedX[i] = row;
            standardizedY[i] = (y[i] - net.yMean) / net.yScale;
        }

        var random = new Random(seed);
        net.w1 = new float[hidden1 * inputs];
        net.b1 = new float[hidden1];
        net.w2 = new float[hidden2 * hidden1];
        net.b2 = new float[hidden2];
        net.w3 = new float[hidden2];
        net.wSkip = new float[inputs];

        var limit1 = (float)Math.Sqrt(6.0 / (inputs + hidden1));
        for (var k = 0; k < net.w1.Length; k++) net.w1[k] = (float)((random.NextDouble() * 2 - 1) * limit1);
        var limit2 = (float)Math.Sqrt(6.0 / (hidden1 + hidden2));
        for (var k = 0; k < net.w2.Length; k++) net.w2[k] = (float)((random.NextDouble() * 2 - 1) * limit2);
        var limit3 = (float)Math.Sqrt(6.0 / (hidden2 + 1));
        for (var k = 0; k < hidden2; k++) net.w3[k] = (float)((random.NextDouble() * 2 - 1) * limit3);
        var limitSkip = (float)(0.25 / Math.Sqrt(Math.Max(1, inputs)));
        for (var j = 0; j < inputs; j++) net.wSkip[j] = (float)((random.NextDouble() * 2 - 1) * limitSkip);
        net.b3 = 0f;

        var oW1 = 0;
        var oB1 = oW1 + net.w1.Length;
        var oW2 = oB1 + hidden1;
        var oB2 = oW2 + net.w2.Length;
        var oW3 = oB2 + hidden2;
        var oB3 = oW3 + hidden2;
        var oWSkip = oB3 + 1;
        var paramCount = oWSkip + inputs;

        var m1 = new float[paramCount];
        var v1 = new float[paramCount];
        var grad = new float[paramCount];
        var order = new int[n];
        for (var i = 0; i < n; i++) order[i] = i;

        var z1 = new float[hidden1];
        var sig1 = new float[hidden1];
        var a1 = new float[hidden1];
        var a2 = new float[hidden2];
        var delta2 = new float[hidden2];
        var delta1 = new float[hidden1];

        var batchSize = Math.Clamp(n / 4, 8, 32);
        var step = 0;
        const float beta1 = 0.9f, beta2 = 0.999f, epsilon = 1e-8f;
        ReadOnlySpan<float> wSkipSpan = net.wSkip;

        for (var epoch = 0; epoch < epochs; epoch++)
        {
            var cosine = 0.5f * (1f + MathF.Cos(MathF.PI * epoch / Math.Max(1, epochs - 1)));
            var lr = learningRateMin + (learningRateMax - learningRateMin) * cosine;

            for (var i = n - 1; i > 0; i--)
            {
                var k = random.Next(i + 1);
                (order[i], order[k]) = (order[k], order[i]);
            }

            for (var start = 0; start < n; start += batchSize)
            {
                var end = Math.Min(n, start + batchSize);
                Array.Clear(grad);
                float batchWeight = 0;

                for (var pos = start; pos < end; pos++)
                {
                    var i = order[pos];
                    var input = standardizedX[i].AsSpan();

                    for (var h = 0; h < hidden1; h++)
                    {
                        var sum = net.b1[h] + TensorPrimitives.Dot(net.w1.AsSpan(h * inputs, inputs), input);
                        sum = Math.Clamp(sum, -20f, 20f);
                        z1[h] = sum;
                        var sig = 1f / (1f + MathF.Exp(-sum));
                        sig1[h] = sig;
                        a1[h] = sum * sig;
                    }

                    var a1Span = a1.AsSpan();
                    for (var h2 = 0; h2 < hidden2; h2++)
                    {
                        var sum = net.b2[h2] + TensorPrimitives.Dot(net.w2.AsSpan(h2 * hidden1, hidden1), a1Span);
                        a2[h2] = MathF.Tanh(sum);
                    }

                    var output = net.b3
                        + TensorPrimitives.Dot(net.w3.AsSpan(), a2.AsSpan())
                        + TensorPrimitives.Dot(wSkipSpan, input);

                    var error = Math.Clamp(output - standardizedY[i], -huber, huber) * weight[i];
                    batchWeight += weight[i];

                    grad[oB3] += error;
                    for (var j = 0; j < inputs; j++) grad[oWSkip + j] += error * input[j];
                    for (var h2 = 0; h2 < hidden2; h2++)
                    {
                        grad[oW3 + h2] += error * a2[h2];
                        var d2 = error * net.w3[h2] * (1f - a2[h2] * a2[h2]);
                        delta2[h2] = d2;
                        grad[oB2 + h2] += d2;
                    }

                    Array.Clear(delta1);
                    for (var h2 = 0; h2 < hidden2; h2++)
                    {
                        var d2 = delta2[h2];
                        var offset = h2 * hidden1;
                        for (var h1 = 0; h1 < hidden1; h1++)
                        {
                            grad[oW2 + offset + h1] += d2 * a1[h1];
                            delta1[h1] += d2 * net.w2[offset + h1];
                        }
                    }

                    for (var h1 = 0; h1 < hidden1; h1++)
                    {
                        var siluDeriv = sig1[h1] * (1f + z1[h1] * (1f - sig1[h1]));
                        var d1 = delta1[h1] * siluDeriv;
                        grad[oB1 + h1] += d1;
                        var offset = h1 * inputs;
                        for (var j = 0; j < inputs; j++) grad[oW1 + offset + j] += d1 * input[j];
                    }
                }

                if (batchWeight <= 0) continue;
                step++;
                var correction1 = 1f - MathF.Pow(beta1, step);
                var correction2 = 1f - MathF.Pow(beta2, step);

                for (var p = 0; p < paramCount; p++)
                {
                    var g = Math.Clamp(grad[p] / batchWeight, -5f, 5f);
                    m1[p] = beta1 * m1[p] + (1f - beta1) * g;
                    v1[p] = beta2 * v1[p] + (1f - beta2) * g * g;
                    var adamStep = (m1[p] / correction1) / (MathF.Sqrt(v1[p] / correction2) + epsilon);

                    var paramVal = net.GetParam(p, oB1, oW2, oB2, oW3, oB3, oWSkip);
                    float decay = 0f;
                    if (p < oB1 || (p >= oW2 && p < oB2) || (p >= oW3 && p < oB3))
                    {
                        decay = l2Hidden * paramVal;
                    }
                    else if (p >= oWSkip)
                    {
                        decay = l2Skip * paramVal;
                    }

                    net.AddParam(p, -lr * (adamStep + decay), oB1, oW2, oB2, oW3, oB3, oWSkip);
                }
            }
        }

        return net;
    }

    public float Predict(float[] x)
    {
        if (isConstant || inputs == 0 || x.Length < inputs)
        {
            return yMean;
        }

        float[]? rentedIn = null;
        Span<float> zIn = inputs <= 64
            ? stackalloc float[inputs]
            : (rentedIn = ArrayPool<float>.Shared.Rent(inputs)).AsSpan(0, inputs);

        float[]? rentedA1 = null;
        Span<float> a1 = h1Size <= 64
            ? stackalloc float[h1Size]
            : (rentedA1 = ArrayPool<float>.Shared.Rent(h1Size)).AsSpan(0, h1Size);

        try
        {
            for (var j = 0; j < inputs; j++) zIn[j] = (x[j] - mean[j]) / scale[j];

            for (var h1 = 0; h1 < h1Size; h1++)
            {
                var sum = b1[h1] + TensorPrimitives.Dot(w1.AsSpan(h1 * inputs, inputs), zIn);
                sum = Math.Clamp(sum, -20f, 20f);
                a1[h1] = sum / (1f + MathF.Exp(-sum));
            }

            var output = b3 + TensorPrimitives.Dot(wSkip, zIn);
            for (var h2 = 0; h2 < h2Size; h2++)
            {
                var sum = b2[h2] + TensorPrimitives.Dot(w2.AsSpan(h2 * h1Size, h1Size), a1);
                output += w3[h2] * MathF.Tanh(sum);
            }

            return yMean + output * yScale;
        }
        finally
        {
            if (rentedIn is not null) ArrayPool<float>.Shared.Return(rentedIn);
            if (rentedA1 is not null) ArrayPool<float>.Shared.Return(rentedA1);
        }
    }

    private float GetParam(int p, int oB1, int oW2, int oB2, int oW3, int oB3, int oWSkip)
    {
        if (p < oB1) return w1[p];
        if (p < oW2) return b1[p - oB1];
        if (p < oB2) return w2[p - oW2];
        if (p < oW3) return b2[p - oB2];
        if (p < oB3) return w3[p - oW3];
        if (p < oWSkip) return b3;
        return wSkip[p - oWSkip];
    }

    private void AddParam(int p, float delta, int oB1, int oW2, int oB2, int oW3, int oB3, int oWSkip)
    {
        if (p < oB1) w1[p] += delta;
        else if (p < oW2) b1[p - oB1] += delta;
        else if (p < oB2) w2[p - oW2] += delta;
        else if (p < oW3) b2[p - oB2] += delta;
        else if (p < oB3) w3[p - oW3] += delta;
        else if (p < oWSkip) b3 += delta;
        else wSkip[p - oWSkip] += delta;
    }
}

/// <summary>Average of several independently seeded Deep Residual MLP networks.</summary>
internal sealed class NeuralNetBag
{
    private readonly List<TinyNeuralNet> members = [];

    public static NeuralNetBag Fit(float[][] x, float[] y, float[] weight, int seed, int bagSize = 3)
    {
        var bag = new NeuralNetBag();
        for (var k = 0; k < bagSize; k++)
        {
            bag.members.Add(TinyNeuralNet.Fit(x, y, weight, seed + 7919 * (k + 1)));
        }
        return bag;
    }

    public float Predict(float[] x)
    {
        if (members.Count == 0) return 0f;
        float total = 0f;
        for (var i = 0; i < members.Count; i++) total += members[i].Predict(x);
        return total / members.Count;
    }
}

/// <summary>
/// Closed-form Weighted Ridge Regression with standardized features and exact Gaussian elimination solver.
/// Deterministic, immune to collinearity among cyclical/lag features, and exact on constant targets.
/// </summary>
internal sealed class RidgeLinearModel
{
    private double[] mean = [];
    private double[] scale = [];
    private double[] weights = [];
    private double yMean;
    private bool isConstant;

    public static RidgeLinearModel Fit(float[][] x, float[] y, float[] sampleWeights, double alpha = 3.0)
    {
        var model = new RidgeLinearModel();
        var n = x.Length;
        if (n == 0)
        {
            model.isConstant = true;
            return model;
        }

        var d = x[0].Length;
        double wSum = 0, wySum = 0;
        for (var i = 0; i < n; i++)
        {
            wSum += sampleWeights[i];
            wySum += sampleWeights[i] * y[i];
        }
        model.yMean = wSum > 0 ? wySum / wSum : 0d;

        double wyVar = 0;
        for (var i = 0; i < n; i++)
        {
            var dy = y[i] - model.yMean;
            wyVar += sampleWeights[i] * dy * dy;
        }
        if ((wSum > 0 ? wyVar / wSum : 0d) < 1e-10 || d == 0)
        {
            model.isConstant = true;
            return model;
        }

        model.mean = new double[d];
        model.scale = new double[d];
        model.weights = new double[d];

        for (var j = 0; j < d; j++)
        {
            double sum = 0, sq = 0;
            for (var i = 0; i < n; i++)
            {
                double val = x[i][j];
                sum += val;
                sq += val * val;
            }
            var m = sum / n;
            var v = Math.Max(0d, sq / n - m * m);
            model.mean[j] = m;
            model.scale[j] = v > 1e-10 ? Math.Sqrt(v) : 1d;
        }

        var avgWeight = wSum / n;
        var effAlpha = alpha * Math.Max(0.25, avgWeight);

        var a = new double[d, d];
        var b = new double[d];
        var zx = new double[d];

        for (var i = 0; i < n; i++)
        {
            var w = (double)sampleWeights[i];
            if (w <= 0) continue;
            var yc = y[i] - model.yMean;
            for (var j = 0; j < d; j++) zx[j] = (x[i][j] - model.mean[j]) / model.scale[j];

            for (var j = 0; j < d; j++)
            {
                var wj = w * zx[j];
                b[j] += wj * yc;
                for (var k = j; k < d; k++)
                {
                    a[j, k] += wj * zx[k];
                }
            }
        }

        for (var j = 0; j < d; j++)
        {
            a[j, j] += effAlpha;
            for (var k = 0; k < j; k++)
            {
                a[j, k] = a[k, j];
            }
        }

        model.weights = SolveLinearSystem(a, b, d);
        return model;
    }

    public float Predict(float[] x)
    {
        if (isConstant || weights.Length == 0 || x.Length < weights.Length)
        {
            return (float)yMean;
        }
        var sum = yMean;
        for (var j = 0; j < weights.Length; j++)
        {
            sum += weights[j] * ((x[j] - mean[j]) / scale[j]);
        }
        return (float)sum;
    }

    private static double[] SolveLinearSystem(double[,] a, double[] b, int n)
    {
        var mat = (double[,])a.Clone();
        var rhs = (double[])b.Clone();

        for (var col = 0; col < n; col++)
        {
            var pivot = col;
            var maxVal = Math.Abs(mat[col, col]);
            for (var row = col + 1; row < n; row++)
            {
                var val = Math.Abs(mat[row, col]);
                if (val > maxVal)
                {
                    maxVal = val;
                    pivot = row;
                }
            }

            if (pivot != col)
            {
                for (var k = col; k < n; k++) (mat[col, k], mat[pivot, k]) = (mat[pivot, k], mat[col, k]);
                (rhs[col], rhs[pivot]) = (rhs[pivot], rhs[col]);
            }

            var diag = mat[col, col];
            if (Math.Abs(diag) < 1e-12) continue;

            for (var row = col + 1; row < n; row++)
            {
                var factor = mat[row, col] / diag;
                if (factor == 0) continue;
                for (var k = col; k < n; k++) mat[row, k] -= factor * mat[col, k];
                rhs[row] -= factor * rhs[col];
            }
        }

        var sol = new double[n];
        for (var row = n - 1; row >= 0; row--)
        {
            var sum = rhs[row];
            for (var col = row + 1; col < n; col++) sum -= mat[row, col] * sol[col];
            sol[row] = Math.Abs(mat[row, row]) >= 1e-12 ? sum / mat[row, row] : 0d;
        }
        return sol;
    }
}
