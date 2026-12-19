using System.Collections.Concurrent;

namespace KittenRemoteControl
{
    /// <summary>
    /// Marshals work from HTTP handler threads onto the game's main/simulation thread.
    ///
    /// HTTP handlers queue control mutations here and wait for them to execute from the per-frame
    /// hook (RemoteControlMain.OnAfterUi). Request cancellation and mod unload cancel work that has
    /// not started, so an expired command cannot execute on a later frame.
    /// </summary>
    public static class MainThreadDispatcher
    {
        private interface IQueuedWork
        {
            void Execute();
            void Cancel();
        }

        private static readonly ConcurrentQueue<IQueuedWork> Queue = new();
        private static readonly object Gate = new();
        private static bool _accepting = true;

        /// <summary>Queue an action to run on the next main-thread frame without waiting.</summary>
        public static void Enqueue(Action action)
        {
            ArgumentNullException.ThrowIfNull(action);
            EnqueueWork(new QueuedWork<bool>(() => { action(); return true; }, CancellationToken.None));
        }

        /// <summary>Queue a command and wait for its result or cancellation.</summary>
        public static T Invoke<T>(Func<T> action, CancellationToken cancellationToken = default)
        {
            ArgumentNullException.ThrowIfNull(action);
            var work = new QueuedWork<T>(action, cancellationToken);
            EnqueueWork(work);
            return work.Wait();
        }

        public static void Invoke(Action action, CancellationToken cancellationToken = default)
            => Invoke(() => { action(); return true; }, cancellationToken);

        private static void EnqueueWork(IQueuedWork work)
        {
            lock (Gate)
            {
                if (!_accepting)
                    throw new InvalidOperationException("The mod is shutting down and no longer accepts commands");
                Queue.Enqueue(work);
            }
        }

        /// <summary>Allow commands after the mod starts or restarts.</summary>
        public static void StartAccepting()
        {
            lock (Gate) _accepting = true;
        }

        /// <summary>Reject new commands and cancel queued work before server shutdown.</summary>
        public static void StopAccepting()
        {
            List<IQueuedWork> pending;
            lock (Gate)
            {
                _accepting = false;
                pending = DrainQueue();
            }
            foreach (var work in pending) work.Cancel();
        }

        /// <summary>Discard actions when the mod unloads.</summary>
        public static void Clear()
        {
            List<IQueuedWork> pending;
            lock (Gate) pending = DrainQueue();
            foreach (var work in pending) work.Cancel();
        }

        /// <summary>Run all queued actions. Call this from the main thread once per frame.</summary>
        public static void Drain()
        {
            while (true)
            {
                IQueuedWork? work;
                lock (Gate) Queue.TryDequeue(out work);
                if (work == null) return;
                work.Execute();
            }
        }

        private static List<IQueuedWork> DrainQueue()
        {
            var pending = new List<IQueuedWork>();
            while (Queue.TryDequeue(out var work)) pending.Add(work);
            return pending;
        }

        private sealed class QueuedWork<T> : IQueuedWork
        {
            private readonly Func<T> _action;
            private readonly CancellationToken _cancellationToken;
            private readonly TaskCompletionSource<T> _completion =
                new(TaskCreationOptions.RunContinuationsAsynchronously);
            private readonly CancellationTokenRegistration _registration;
            private int _state;

            public QueuedWork(Func<T> action, CancellationToken cancellationToken)
            {
                _action = action;
                _cancellationToken = cancellationToken;
                _registration = cancellationToken.Register(static state => ((QueuedWork<T>)state!).Cancel(), this);
            }

            public T Wait() => _completion.Task.GetAwaiter().GetResult();

            public void Execute()
            {
                if (Interlocked.CompareExchange(ref _state, 1, 0) != 0) return;
                _registration.Dispose();
                if (_cancellationToken.IsCancellationRequested)
                {
                    _completion.TrySetCanceled(_cancellationToken);
                    Volatile.Write(ref _state, 2);
                    return;
                }

                try { _completion.TrySetResult(_action()); }
                catch (Exception ex)
                {
                    _completion.TrySetException(ex);
                    Console.WriteLine($"[KittenRemoteControl] Main-thread action failed: {ex.Message}");
                }
                finally { Volatile.Write(ref _state, 2); }
            }

            public void Cancel()
            {
                if (Interlocked.CompareExchange(ref _state, 2, 0) != 0) return;
                _completion.TrySetCanceled(_cancellationToken);
                if (!_cancellationToken.IsCancellationRequested) _registration.Dispose();
            }
        }
    }
}
