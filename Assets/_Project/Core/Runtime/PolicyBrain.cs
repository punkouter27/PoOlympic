using System;
using System.Collections.Generic;
using Unity.InferenceEngine;

namespace PoOlympic
{
    /// <summary>
    /// Batch-1 ONNX policy on the Inference Engine CPU backend. Outputs are exactly the graph's `ctrl` (final PD
    /// targets, already clipped) and `action_raw` (fed back as last_action) — C# does no action math.
    /// </summary>
    public sealed class PolicyBrain : IDisposable
    {
        readonly Worker _worker;
        readonly Tensor<float> _input;
        readonly int _obsDim;

        public PolicyBrain(ModelAsset asset, int obsDim)
        {
            _obsDim = obsDim;
            _worker = new Worker(ModelLoader.Load(asset), BackendType.CPU);
            _input = new Tensor<float>(new TensorShape(1, obsDim));
        }

        public void Run(float[] obs, float[] ctrl, float[] actionRaw)
        {
            if (obs.Length != _obsDim) throw new ArgumentException("obs length");
            _input.Upload(obs);
            _worker.Schedule(_input);
            using var c = (_worker.PeekOutput("ctrl") as Tensor<float>).ReadbackAndClone();
            using var a = (_worker.PeekOutput("action_raw") as Tensor<float>).ReadbackAndClone();
            var cArr = c.DownloadToArray();
            var aArr = a.DownloadToArray();
            Array.Copy(cArr, ctrl, ctrl.Length);
            Array.Copy(aArr, actionRaw, actionRaw.Length);
        }

        public void Dispose()
        {
            _input?.Dispose();
            _worker?.Dispose();
        }
    }

    /// <summary>
    /// Item #15 (Batched Multi-Athlete ONNX Scheduler):
    /// Evaluates N athletes sharing a dynamic-batch ONNX policy in a single Inference Engine tensor pass
    /// (<c>TensorShape(N, obsDim)</c>) with pre-allocated pinned staging buffers. Automatically falls back to
    /// sequential batch-1 passes for legacy static-batch ONNX models so existing assets continue to work identically.
    /// </summary>
    public sealed class BatchedPolicyBrain : IDisposable
    {
        readonly Worker _worker;
        readonly int _obsDim;
        readonly int _actDim;
        readonly bool _supportsDynamicBatch;
        Tensor<float> _input;
        int _allocatedBatch;
        float[] _flatObs;

        public bool SupportsDynamicBatch => _supportsDynamicBatch;

        public BatchedPolicyBrain(ModelAsset asset, int obsDim, int actDim, BackendType backend = BackendType.CPU)
        {
            _obsDim = obsDim;
            _actDim = actDim;
            var model = ModelLoader.Load(asset);
            // Dynamic batch ONNX graphs have a symbolic (non-1) dim 0
            _supportsDynamicBatch = model.inputs.Count > 0 && model.inputs[0].shape.Get(0) != 1;
            _worker = new Worker(model, backend);
            EnsureBatchBuffer(1);
        }

        void EnsureBatchBuffer(int batch)
        {
            if (_allocatedBatch == batch && _input != null) return;
            _input?.Dispose();
            _allocatedBatch = batch;
            _input = new Tensor<float>(new TensorShape(batch, _obsDim));
            _flatObs = new float[batch * _obsDim];
        }

        public void RunBatch(IReadOnlyList<float[]> obsBatch, IReadOnlyList<float[]> ctrlBatch, IReadOnlyList<float[]> actionRawBatch)
        {
            int n = obsBatch.Count;
            if (n == 0) return;

            if (!_supportsDynamicBatch || n == 1)
            {
                EnsureBatchBuffer(1);
                for (int i = 0; i < n; i++)
                {
                    _input.Upload(obsBatch[i]);
                    _worker.Schedule(_input);
                    using var c = (_worker.PeekOutput("ctrl") as Tensor<float>).ReadbackAndClone();
                    using var a = (_worker.PeekOutput("action_raw") as Tensor<float>).ReadbackAndClone();
                    var cArr = c.DownloadToArray();
                    var aArr = a.DownloadToArray();
                    Array.Copy(cArr, ctrlBatch[i], _actDim);
                    Array.Copy(aArr, actionRawBatch[i], _actDim);
                }
                return;
            }

            EnsureBatchBuffer(n);
            for (int i = 0; i < n; i++)
                Array.Copy(obsBatch[i], 0, _flatObs, i * _obsDim, _obsDim);

            _input.Upload(_flatObs);
            _worker.Schedule(_input);
            using var cb = (_worker.PeekOutput("ctrl") as Tensor<float>).ReadbackAndClone();
            using var ab = (_worker.PeekOutput("action_raw") as Tensor<float>).ReadbackAndClone();
            var cAll = cb.DownloadToArray();
            var aAll = ab.DownloadToArray();
            for (int i = 0; i < n; i++)
            {
                Array.Copy(cAll, i * _actDim, ctrlBatch[i], 0, _actDim);
                Array.Copy(aAll, i * _actDim, actionRawBatch[i], 0, _actDim);
            }
        }

        public void Dispose()
        {
            _input?.Dispose();
            _worker?.Dispose();
        }
    }

    /// <summary>
    /// The brain's PPO critic (tools/export_critic.py → &lt;brain&gt;.critic.onnx): obs → value, the return the policy
    /// expects from here on. Read-only telemetry for the broadcast (brain confidence) — never feeds back into ctrl.
    /// </summary>
    public sealed class PolicyCritic : IDisposable
    {
        readonly Worker _worker;
        readonly Tensor<float> _input;
        public readonly int ObsDim;

        public PolicyCritic(ModelAsset asset)
        {
            var model = ModelLoader.Load(asset);
            ObsDim = model.inputs[0].shape.Get(1);
            _worker = new Worker(model, BackendType.CPU);
            _input = new Tensor<float>(new TensorShape(1, ObsDim));
        }

        public float Run(float[] obs)
        {
            _input.Upload(obs);
            _worker.Schedule(_input);
            using var v = (_worker.PeekOutput("value") as Tensor<float>).ReadbackAndClone();
            return v.DownloadToArray()[0];
        }

        public void Dispose()
        {
            _input?.Dispose();
            _worker?.Dispose();
        }
    }
}
