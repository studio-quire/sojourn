using System.Diagnostics;
using System.Runtime.CompilerServices;

namespace Sojourn.Core;

/// <summary>
/// A few threads of our own for work that would otherwise go to .NET's shared thread pool: the view's loading and
/// building (textures fetched from disk and decoded, meshes, sculpts and terrain built) and the collision model's.
/// The pool also runs everything LibreMetaverse hands it (every event-queue message, a crossing's CrossedRegion among
/// them) and the session's own continuations, so a region crossing queued behind the view's work there: on the blind
/// tester's PC, short of memory, a description woke the view as her train crossed into Deltote and the pool's longest
/// wait was 1.6 s, 21 threads busy and 136 items waiting, her train's script starting over (2026-12-04). Here the work
/// waits in its own queue, and the pool keeps its threads for the session.
///
/// Work goes in four ways: <see cref="Post"/> (fire and forget), <see cref="Run{T}"/> (a task for its result),
/// <c>await set.Yield()</c> (the rest of an async method on these threads: after a network fetch, whose continuation
/// lands on the pool) and <c>await set.Delay(ms)</c> (the same after a wait, for pumps and polls; their timers are kept
/// here too). An await with ConfigureAwait(false) on something that completes later goes back to the pool, so a method
/// that must stay here yields again after one. First in, first out; exceptions from posted work are counted and passed
/// to <see cref="Failed"/>, never thrown on the thread.
///
/// The sets are made once a process, by name (<see cref="Named"/>), and kept: the renderer out of sight is made again
/// after a lost GPU, and its new stores share the threads. <see cref="PoolLag"/>'s thread samples each set ten times a
/// second for the crossing line (<see cref="Held"/>). For comparing: SOJOURN_OWN_THREADS=0 sends every set's work to the
/// shared pool as before; SOJOURN_TEST_SLOW_WORK_MS=N holds each item N ms before it runs, standing in for threads
/// waiting on a disk that pages.
/// Claude Opus 5.5, 2026-12-04.
/// </summary>
public sealed class WorkerSet
{
    static readonly List<WorkerSet> Sets = new();
    static readonly bool OnPool = Environment.GetEnvironmentVariable("SOJOURN_OWN_THREADS") == "0";
    static readonly int SlowMs = int.TryParse(Environment.GetEnvironmentVariable("SOJOURN_TEST_SLOW_WORK_MS"), out int s) ? s : 0;

    /// <summary>The set of this name, made the first time; asked again it's grown to <paramref name="threads"/> if it
    /// has fewer, and given <paramref name="priority"/>.</summary>
    /// <param name="what">what its work is, for the log ("the view's loading")</param>
    public static WorkerSet Named(string name, string what, int threads, ThreadPriority priority)
    {
        lock (Sets)
        {
            var set = Sets.Find(x => x.Name == name);
            if (set == null) Sets.Add(set = new WorkerSet(name, what));
            set.Grow(Math.Max(1, threads), priority);
            return set;
        }
    }

    public static WorkerSet[] All { get { lock (Sets) return Sets.ToArray(); } }

    /// <summary>Posted work that threw (the set's name and the exception), for whoever logs.</summary>
    public static Action<string, Exception>? Failed { get; set; }

    public string Name { get; }
    public string What { get; }
    public int Threads { get { lock (_gate) return _threads.Count; } }
    public ThreadPriority Priority { get; private set; } = ThreadPriority.Normal;
    /// <summary>Running now, and waiting to run (not counting timers not yet due).</summary>
    public int Busy => Volatile.Read(ref _busy);
    public int Queued { get { lock (_gate) return _queue.Count + Volatile.Read(ref _poolWaiting); } }
    /// <summary>Items run since the start, and the time they took.</summary>
    public long Done => Interlocked.Read(ref _done);
    public double BusySeconds => Interlocked.Read(ref _busyTicks) / (double)Stopwatch.Frequency;

    readonly object _gate = new();
    readonly Queue<(Action Work, long At)> _queue = new();
    readonly PriorityQueue<Action, long> _timers = new();   // by when they're due (Stopwatch timestamps)
    readonly List<Thread> _threads = new();
    int _busy, _poolWaiting;   // (on the pool: posted and not yet started)
    long _done, _busyTicks;
    [ThreadStatic] static WorkerSet? _current;

    WorkerSet(string name, string what)
    {
        Name = name;
        What = what;
    }

    void Grow(int threads, ThreadPriority priority)
    {
        lock (_gate)
        {
            Priority = priority;
            foreach (var t in _threads) t.Priority = priority;
            if (OnPool) return;
            while (_threads.Count < threads)
            {
                var t = new Thread(Loop) { IsBackground = true, Name = $"{Name} {_threads.Count + 1}", Priority = priority };
                _threads.Add(t);
                t.Start();
            }
        }
    }

    /// <summary>Whether the calling thread is one of this set's.</summary>
    public bool OnThisSet => ReferenceEquals(_current, this);

    public void Post(Action work)
    {
        if (OnPool)
        {
            Interlocked.Increment(ref _poolWaiting);
            ThreadPool.UnsafeQueueUserWorkItem(static x =>
            {
                Interlocked.Decrement(ref x.Set._poolWaiting);
                x.Set.Execute(x.Work);
            }, (Set: this, Work: work), preferLocal: false);
            return;
        }
        lock (_gate)
        {
            _queue.Enqueue((work, Stopwatch.GetTimestamp()));
            Monitor.Pulse(_gate);
        }
    }

    /// <summary>An async method started on one of the set's threads (it runs there to its first await that has to
    /// wait); what it throws goes to <see cref="Failed"/>.</summary>
    public void Post(Func<Task> work) => Post(() =>
    {
        var task = work();
        if (!task.IsCompleted) task.ContinueWith(t => Report(t.Exception!), CancellationToken.None, TaskContinuationOptions.OnlyOnFaulted, TaskScheduler.Default);
        else if (task.IsFaulted) Report(task.Exception!);
    });

    void Report(Exception e)
    {
        try { Failed?.Invoke(Name, e is AggregateException { InnerExceptions.Count: 1 } a ? a.InnerException! : e); } catch { }
    }

    /// <summary>Runs <paramref name="work"/> after <paramref name="ms"/>.</summary>
    public void PostAfter(int ms, Action work)
    {
        if (OnPool) { Task.Delay(ms).ContinueWith(_ => Post(work), CancellationToken.None, TaskContinuationOptions.None, TaskScheduler.Default); return; }
        lock (_gate)
        {
            _timers.Enqueue(work, Stopwatch.GetTimestamp() + ms * Stopwatch.Frequency / 1000);
            Monitor.Pulse(_gate);   // (a thread waiting for a later timer, or for nothing, looks again)
        }
    }

    public Task Run(Action work)
    {
        var done = new TaskCompletionSource();
        Post(() =>
        {
            try { work(); done.SetResult(); }
            catch (Exception e) { done.SetException(e); }
        });
        return done.Task;
    }

    /// <summary>Its result as a task. What awaits it goes on, if it can, on the thread that finished it.</summary>
    public Task<T> Run<T>(Func<T> work)
    {
        var done = new TaskCompletionSource<T>();
        Post(() =>
        {
            try { done.SetResult(work()); }
            catch (Exception e) { done.SetException(e); }
        });
        return done.Task;
    }

    /// <summary><c>await set.Yield()</c>: what follows runs on one of this set's threads (at once if it's on one already).</summary>
    public Hop Yield() => new(this, -1);

    /// <summary><c>await set.Delay(ms)</c>: what follows runs on one of this set's threads after <paramref name="ms"/>.</summary>
    public Hop Delay(int ms) => new(this, Math.Max(0, ms));

    public readonly struct Hop : ICriticalNotifyCompletion
    {
        readonly WorkerSet _set;
        readonly int _ms;   // -1: a yield
        internal Hop(WorkerSet set, int ms) => (_set, _ms) = (set, ms);
        public Hop GetAwaiter() => this;
        public bool IsCompleted => _ms < 0 && !OnPool && _set.OnThisSet;
        public void GetResult() { }
        public void OnCompleted(Action continuation)
        {
            var ec = ExecutionContext.Capture();
            UnsafeOnCompleted(ec == null ? continuation : () => ExecutionContext.Run(ec, static c => ((Action)c!)(), continuation));
        }
        public void UnsafeOnCompleted(Action continuation)
        {
            if (_ms <= 0) _set.Post(continuation);
            else _set.PostAfter(_ms, continuation);
        }
    }

    void Execute(Action work)
    {
        Interlocked.Increment(ref _busy);
        long t0 = Stopwatch.GetTimestamp();
        try
        {
            if (SlowMs > 0) Thread.Sleep(SlowMs);
            work();
        }
        catch (Exception e) { Report(e); }
        finally
        {
            Interlocked.Add(ref _busyTicks, Stopwatch.GetTimestamp() - t0);
            Interlocked.Increment(ref _done);
            Interlocked.Decrement(ref _busy);
        }
    }

    void Loop()
    {
        _current = this;
        while (true)
        {
            Action work;
            lock (_gate)
            {
                while (true)
                {
                    long now = Stopwatch.GetTimestamp();
                    int moved = 0;
                    while (_timers.TryPeek(out var due, out long at) && at <= now)
                    {
                        _timers.Dequeue();
                        _queue.Enqueue((due, at));
                        moved++;
                    }
                    if (moved > 1) Monitor.PulseAll(_gate);   // (the others idle take the rest)
                    if (_queue.Count > 0) break;
                    int wait = _timers.TryPeek(out _, out long next)
                        ? (int)Math.Clamp((next - now) * 1000 / Stopwatch.Frequency + 1, 1, int.MaxValue) : Timeout.Infinite;
                    Monitor.Wait(_gate, wait);
                }
                work = _queue.Dequeue().Work;
            }
            Execute(work);
        }
    }

    // --- what it held, sampled by PoolLag's thread ----------------------------------------------------------------

    const int Kept = 64;   // as PoolLag: 6.4 s at ten a second
    readonly long[] _sampledAt = new long[Kept];
    readonly int[] _sampledBusy = new int[Kept], _sampledQueued = new int[Kept];
    readonly long[] _sampledOldest = new long[Kept];   // ms the oldest waiting item had waited
    int _nextSample;

    internal void Sample(long at)
    {
        int busy, queued;
        long oldest = 0;
        lock (_gate)
        {
            busy = Volatile.Read(ref _busy);
            queued = _queue.Count + Volatile.Read(ref _poolWaiting);
            if (_queue.Count > 0) oldest = (at - _queue.Peek().At) * 1000 / Stopwatch.Frequency;
        }
        int i = _nextSample++ % Kept;
        _sampledAt[i] = 0;   // (a reader skips it while it's half written)
        (_sampledBusy[i], _sampledQueued[i], _sampledOldest[i]) = (busy, queued, Math.Max(0, oldest));
        Volatile.Write(ref _sampledAt[i], at);
    }

    /// <summary>The most it had running and waiting at once, and the longest any item had waited, from samples taken
    /// between <paramref name="from"/> and <paramref name="to"/> (Stopwatch timestamps); null if none was taken then.</summary>
    public (int Busy, int Queued, long OldestMs)? Held(long from, long to)
    {
        (int Busy, int Queued, long OldestMs)? most = null;
        for (int i = 0; i < Kept; i++)
        {
            long at = Volatile.Read(ref _sampledAt[i]);
            if (at == 0 || at < from || at > to) continue;
            var (b, q, o) = (_sampledBusy[i], _sampledQueued[i], _sampledOldest[i]);
            most = most is { } m ? (Math.Max(m.Busy, b), Math.Max(m.Queued, q), Math.Max(m.OldestMs, o)) : (b, q, o);
        }
        return most;
    }

    /// <summary>For the crossing line: "the view's loading on 4 threads of its own: at most 4 busy and 120 waiting, the
    /// longest wait 900 ms", or that it was idle; on the pool (SOJOURN_OWN_THREADS=0) what it had at most.</summary>
    public string? HeldLine(long from, long to)
    {
        if (Held(from, to) is not { } h) return null;
        string where = OnPool ? " (on the shared pool, SOJOURN_OWN_THREADS=0)" : $" on {Threads} threads of its own";
        if (h.Busy == 0 && h.Queued == 0) return $"{What}{where} idle";
        return $"{What}{where}: at most {h.Busy} busy and {h.Queued} waiting" + (h.Queued > 0 && !OnPool ? $", the longest wait {h.OldestMs} ms" : "");
    }
}
