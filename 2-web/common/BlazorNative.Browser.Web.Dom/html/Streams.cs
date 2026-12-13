using BlazorNative.Browser.JavaScript;

namespace BlazorNative.Browser.Web.Dom;

/// <summary>
/// A <c>ReadableStream</c> (Streams §4) with a default controller: its queue of chunks and their sizes, the underlying
/// source's pull and cancel (a script's, or the browser's for bodies and blobs), and the one reader that may hold it.
/// Byte streams' BYOB readers, piping and the writable side are not here yet.
/// </summary>
public sealed class ReadableStreamNative : DomNative
{
    public string State = "readable";
    public JsValue StoredError = JsValue.Undefined;
    public ReaderNative Reader;
    public bool Disturbed;
    public StreamControllerNative Controller;
}

/// <summary>A <c>ReadableStreamDefaultController</c> (§4.6): the queue, the strategy and the source's algorithms.</summary>
public sealed class StreamControllerNative : DomNative
{
    public ReadableStreamNative Stream;
    public readonly Queue<(JsValue Chunk, double Size)> Queue = new Queue<(JsValue, double)>();
    public double QueueTotalSize, HighWaterMark = 1;
    public JsFunction SizeAlgorithm;
    public bool Started, CloseRequested, Pulling, PullAgain;

    /// <summary>The source's pull: a promise (or any value) for when it is done; null for none.</summary>
    public Func<JsValue> Pull;

    /// <summary>The source's cancel with a reason.</summary>
    public Func<JsValue, JsValue> Cancel;
}

/// <summary>A <c>ReadableStreamDefaultReader</c> (§4.3): its stream, its pending reads and its <c>closed</c> promise.</summary>
public sealed class ReaderNative : DomNative
{
    public ReadableStreamNative Stream;
    public readonly Queue<(Action<JsValue> Chunk, Action Close, Action<JsValue> Error)> ReadRequests = new Queue<(Action<JsValue>, Action, Action<JsValue>)>();
    public PromiseCapability Closed;
}

public static class ReadableStreamImpl
{
    private static JsValue Result(DomRealm dom, JsValue value, bool done)
    {
        JsObject o = dom.Realm.NewObject();
        o.CreateDataProperty("value", value);
        o.CreateDataProperty("done", done ? JsValue.True : JsValue.False);
        return new JsValue(o);
    }

    private static JsValue TypeError(DomRealm dom, string message) => JsException.TypeError(message).GetValue(dom.Realm);

    /// <summary>Settles <paramref name="value"/> as a promise would and runs the continuations then.</summary>
    private static void Then(DomRealm dom, JsValue value, Action<JsValue> fulfilled, Action<JsValue> rejected)
        => Promises.PerformPromiseThen(Promises.PromiseResolve(dom.Realm, value), fulfilled, rejected);

    private static JsValue Resolved(DomRealm dom, JsValue value) => new JsValue(Promises.PromiseResolve(dom.Realm, value));

    private static JsValue Rejected(DomRealm dom, JsValue reason)
    {
        PromiseCapability c = Promises.NewPromiseCapability(dom.Realm);
        c.Reject(reason);
        return new JsValue(c.Promise);
    }

    /// <summary>"Set up a ReadableStreamDefaultController" (§4.6.4): start runs now, pulls once it settled.</summary>
    internal static StreamControllerNative SetUp(DomRealm dom, ReadableStreamNative stream, Func<StreamControllerNative, JsValue> start, Func<JsValue> pull, Func<JsValue, JsValue> cancel, double highWaterMark, JsFunction size)
    {
        StreamControllerNative controller = Host.Make(dom, new StreamControllerNative { Stream = stream, Pull = pull, Cancel = cancel, HighWaterMark = highWaterMark, SizeAlgorithm = size }, InterfaceIds.ReadableStreamDefaultController);
        stream.Controller = controller;
        JsValue started = start?.Invoke(controller) ?? JsValue.Undefined;
        Then(dom, started, _ =>
        {
            controller.Started = true;
            PullIfNeeded(dom, controller);
        }, e => Error(dom, controller, e));
        return controller;
    }

    /// <summary>The ReadableStream constructor (§4.2.4): the underlying source's start, pull and cancel, and the strategy.</summary>
    public static ReadableStreamNative Construct(DomRealm dom, JsObject source, Dict_QueuingStrategy strategy)
    {
        var stream = new ReadableStreamNative();
        JsValue type = source?.Get("type") ?? JsValue.Undefined;
        if (!type.IsUndefined && Conversions.ToString(type) != "bytes")
            throw JsException.TypeError($"Failed to construct 'ReadableStream': '{Conversions.ToString(type)}' is not a valid stream type.");
        JsFunction Method(string name) => source?.Get(name) switch
        {
            { IsUndefined: true } => null,
            { O: JsFunction f } => f,
            _ => throw JsException.TypeError($"Failed to construct 'ReadableStream': the source's {name} is not a function."),
        };
        JsFunction start = Method("start"), pull = Method("pull"), cancel = Method("cancel");
        double hwm = strategy.HighWaterMark ?? (type.IsUndefined ? 1 : 0);
        if (double.IsNaN(hwm) || hwm < 0)
            throw JsException.RangeError("Failed to construct 'ReadableStream': the high water mark is invalid.");
        SetUp(dom, stream,
            controller => start == null ? JsValue.Undefined : start.Call1(new JsValue(source), new JsValue(controller.Wrapper)),
            pull == null ? null : () => Call(dom, () => pull.Call1(new JsValue(source), new JsValue(stream.Controller.Wrapper))),
            cancel == null ? null : reason => Call(dom, () => cancel.Call1(new JsValue(source), reason)),
            hwm, strategy.HasSize ? strategy.Size : null);
        return stream;
    }

    /// <summary>A source's algorithm run: its value, or a rejected promise for what it throws.</summary>
    private static JsValue Call(DomRealm dom, Func<JsValue> f)
    {
        try
        {
            return f();
        }
        catch (JsException e)
        {
            return Rejected(dom, e.GetValue(dom.Realm));
        }
    }

    /// <summary>A stream of the browser's own over bytes (a body, a blob): one Uint8Array chunk, then closed.</summary>
    internal static ReadableStreamNative FromBytes(DomRealm dom, byte[] bytes)
    {
        ReadableStreamNative stream = Host.Make(dom, new ReadableStreamNative(), InterfaceIds.ReadableStream);
        bool sent = false;
        SetUp(dom, stream, null, () =>
        {
            if (!sent)
            {
                sent = true;
                if (bytes.Length > 0)
                    Enqueue(dom, stream.Controller, new JsValue(BodyImpl.Uint8Array(dom, bytes)));
                Close(dom, stream.Controller);
            }
            return JsValue.Undefined;
        }, null, 0, null);
        return stream;
    }

    /// <summary>A stream of the browser's own fed chunk by chunk by C# code (a tee's branches).</summary>
    internal static ReadableStreamNative Manual(DomRealm dom, Func<JsValue> pull, Func<JsValue, JsValue> cancel)
    {
        ReadableStreamNative stream = Host.Make(dom, new ReadableStreamNative(), InterfaceIds.ReadableStream);
        SetUp(dom, stream, null, pull, cancel, 0, null);
        return stream;
    }

    // ---- the controller's algorithms (§4.6.5)

    internal static double? DesiredSize(StreamControllerNative c) => c.Stream.State switch
    {
        "errored" => null,
        "closed" => 0,
        _ => c.HighWaterMark - c.QueueTotalSize,
    };

    private static bool ShouldPull(StreamControllerNative c)
        => c.Started && !c.CloseRequested && c.Stream.State == "readable"
            && (c.Stream.Reader is { ReadRequests.Count: > 0 } || DesiredSize(c) > 0);

    internal static void PullIfNeeded(DomRealm dom, StreamControllerNative c)
    {
        if (!ShouldPull(c) || c.Pull == null)
            return;
        if (c.Pulling)
        {
            c.PullAgain = true;
            return;
        }
        c.Pulling = true;
        Then(dom, c.Pull(), _ =>
        {
            c.Pulling = false;
            if (c.PullAgain)
            {
                c.PullAgain = false;
                PullIfNeeded(dom, c);
            }
        }, e => Error(dom, c, e));
    }

    internal static void Enqueue(DomRealm dom, StreamControllerNative c, JsValue chunk)
    {
        ReadableStreamNative stream = c.Stream;
        if (stream.Reader is { ReadRequests.Count: > 0 } reader)
            reader.ReadRequests.Dequeue().Chunk(chunk);
        else
        {
            double size = 1;
            if (c.SizeAlgorithm != null)
            {
                try
                {
                    size = Conversions.ToNumber(c.SizeAlgorithm.Call1(JsValue.Undefined, chunk));
                }
                catch (JsException e)
                {
                    Error(dom, c, e.GetValue(dom.Realm));
                    throw;
                }
            }
            if (double.IsNaN(size) || size < 0 || double.IsInfinity(size))
            {
                JsException e = JsException.RangeError("The chunk's size is not a finite, non-negative number.");
                Error(dom, c, e.GetValue(dom.Realm));
                throw e;
            }
            c.Queue.Enqueue((chunk, size));
            c.QueueTotalSize += size;
        }
        PullIfNeeded(dom, c);
    }

    internal static void Close(DomRealm dom, StreamControllerNative c)
    {
        c.CloseRequested = true;
        if (c.Queue.Count == 0)
            CloseStream(dom, c.Stream);
    }

    private static void CloseStream(DomRealm dom, ReadableStreamNative stream)
    {
        stream.State = "closed";
        if (stream.Reader is not { } reader)
            return;
        while (reader.ReadRequests.Count > 0)
            reader.ReadRequests.Dequeue().Close();
        reader.Closed?.Resolve(JsValue.Undefined);
    }

    internal static void Error(DomRealm dom, StreamControllerNative c, JsValue e)
    {
        ReadableStreamNative stream = c.Stream;
        if (stream.State != "readable")
            return;
        c.Queue.Clear();
        c.QueueTotalSize = 0;
        (stream.State, stream.StoredError) = ("errored", e);
        if (stream.Reader is not { } reader)
            return;
        while (reader.ReadRequests.Count > 0)
            reader.ReadRequests.Dequeue().Error(e);
        reader.Closed?.Reject(e);
    }

    /// <summary>"ReadableStreamCancel" (§4.9.1): closed, the queue dropped, the source's cancel awaited.</summary>
    internal static JsValue Cancel(DomRealm dom, ReadableStreamNative stream, JsValue reason)
    {
        stream.Disturbed = true;
        if (stream.State == "closed")
            return Resolved(dom, JsValue.Undefined);
        if (stream.State == "errored")
            return Rejected(dom, stream.StoredError);
        CloseStream(dom, stream);
        StreamControllerNative c = stream.Controller;
        c.Queue.Clear();
        c.QueueTotalSize = 0;
        JsValue cancelled = c.Cancel?.Invoke(reason) ?? JsValue.Undefined;
        PromiseCapability result = Promises.NewPromiseCapability(dom.Realm);
        Then(dom, cancelled, _ => result.Resolve(JsValue.Undefined), e => result.Reject(e));
        return new JsValue(result.Promise);
    }

    /// <summary>"ReadableStreamDefaultReaderRead" (§4.4): a chunk from the queue, else a request the next enqueue fulfils.</summary>
    internal static void Read(DomRealm dom, ReaderNative reader, Action<JsValue> chunk, Action close, Action<JsValue> error)
    {
        ReadableStreamNative stream = reader.Stream;
        stream.Disturbed = true;
        switch (stream.State)
        {
            case "closed":
                close();
                return;
            case "errored":
                error(stream.StoredError);
                return;
        }
        StreamControllerNative c = stream.Controller;
        if (c.Queue.Count > 0)
        {
            (JsValue value, double size) = c.Queue.Dequeue();
            c.QueueTotalSize = Math.Max(0, c.QueueTotalSize - size);
            if (c.CloseRequested && c.Queue.Count == 0)
                CloseStream(dom, stream);
            else
                PullIfNeeded(dom, c);
            chunk(value);
            return;
        }
        reader.ReadRequests.Enqueue((chunk, close, error));
        PullIfNeeded(dom, c);
    }

    // ---- the interface

    public static bool get_locked(DomRealm dom, ReadableStreamNative self) => self.Reader != null;

    public static JsValue cancel(DomRealm dom, ReadableStreamNative self, JsValue reason)
        => self.Reader != null ? Rejected(dom, TypeError(dom, "Cannot cancel a locked stream.")) : Cancel(dom, self, reason);

    public static ReaderNative getReader(DomRealm dom, ReadableStreamNative self, Dict_ReadableStreamGetReaderOptions options)
    {
        if (options.HasMode)
            throw JsException.TypeError("Failed to execute 'getReader' on 'ReadableStream': BYOB readers are not supported yet.");
        return Acquire(dom, self);
    }

    /// <summary>"AcquireReadableStreamDefaultReader" (§4.3.2).</summary>
    internal static ReaderNative Acquire(DomRealm dom, ReadableStreamNative stream)
    {
        if (stream.Reader != null)
            throw JsException.TypeError("The stream is locked to a reader.");
        ReaderNative reader = Host.Make(dom, new ReaderNative(), InterfaceIds.ReadableStreamDefaultReader);
        Attach(dom, reader, stream);
        return reader;
    }

    internal static void Attach(DomRealm dom, ReaderNative reader, ReadableStreamNative stream)
    {
        (reader.Stream, stream.Reader) = (stream, reader);
        reader.Closed = Promises.NewPromiseCapability(dom.Realm);
        if (stream.State == "closed")
            reader.Closed.Resolve(JsValue.Undefined);
        else if (stream.State == "errored")
            reader.Closed.Reject(stream.StoredError);
    }

    /// <summary>tee (§4.9.1, "ReadableStreamDefaultTee"): two branches fed by one reader; cancelled when both are.</summary>
    public static ReadableStreamNative[] tee(DomRealm dom, ReadableStreamNative self)
    {
        ReaderNative reader = Acquire(dom, self);
        ReadableStreamNative a = null, b = null;
        bool reading = false, cancelledA = false, cancelledB = false;
        JsValue reasonA = JsValue.Undefined, reasonB = JsValue.Undefined;
        PromiseCapability cancelled = Promises.NewPromiseCapability(dom.Realm);
        JsValue Pull()
        {
            if (reading)
                return JsValue.Undefined;
            reading = true;
            Read(dom, reader, chunk =>
            {
                reading = false;
                if (!cancelledA)
                    Enqueue(dom, a.Controller, chunk);
                if (!cancelledB)
                    Enqueue(dom, b.Controller, chunk);
            }, () =>
            {
                reading = false;
                if (!cancelledA)
                    Close(dom, a.Controller);
                if (!cancelledB)
                    Close(dom, b.Controller);
                cancelled.Resolve(JsValue.Undefined);
            }, e =>
            {
                reading = false;
                Error(dom, a.Controller, e);
                Error(dom, b.Controller, e);
                cancelled.Resolve(JsValue.Undefined);
            });
            return JsValue.Undefined;
        }
        JsValue CancelBranch(bool first, JsValue reason)
        {
            if (first)
                (cancelledA, reasonA) = (true, reason);
            else
                (cancelledB, reasonB) = (true, reason);
            if (cancelledA && cancelledB)
            {
                JsArray reasons = dom.Realm.NewArray([reasonA, reasonB]);
                Then(dom, Cancel(dom, self, new JsValue(reasons)), v => cancelled.Resolve(v), e => cancelled.Reject(e));
            }
            return new JsValue(cancelled.Promise);
        }
        a = Manual(dom, Pull, r => CancelBranch(true, r));
        b = Manual(dom, Pull, r => CancelBranch(false, r));
        return [a, b];
    }

    /// <summary>The asynchronous iterator (§4.2.5): reads through a reader it holds; <c>return()</c> cancels unless <c>preventCancel</c>.</summary>
    public static JsObject AsyncIterator(DomRealm dom, ReadableStreamNative self, ReadOnlySpan<JsValue> args)
    {
        bool preventCancel = args.Length > 0 && args[0].O is JsObject options && Conversions.ToBoolean(options.Get("preventCancel"));
        ReaderNative reader = Acquire(dom, self);
        JsObject iterator = new JsObject(Shape.Root(dom.Realm.AsyncIteratorPrototype ?? dom.Realm.ObjectPrototype, 0));
        dom.Realm.Method(iterator, "next", 0, (_, _) =>
        {
            if (reader.Stream == null)
                return Resolved(dom, Result(dom, JsValue.Undefined, true));
            PromiseCapability c = Promises.NewPromiseCapability(dom.Realm);
            Read(dom, reader, chunk => c.Resolve(Result(dom, chunk, false)), () =>
            {
                Release(dom, reader);
                c.Resolve(Result(dom, JsValue.Undefined, true));
            }, e =>
            {
                Release(dom, reader);
                c.Reject(e);
            });
            return new JsValue(c.Promise);
        });
        dom.Realm.Method(iterator, "return", 1, (_, a) =>
        {
            JsValue value = Realm.Arg(a, 0);
            if (reader.Stream == null)
                return Resolved(dom, Result(dom, value, true));
            ReadableStreamNative stream = reader.Stream;
            if (preventCancel)
            {
                Release(dom, reader);
                return Resolved(dom, Result(dom, value, true));
            }
            JsValue cancelled = Cancel(dom, stream, value);
            Release(dom, reader);
            PromiseCapability c = Promises.NewPromiseCapability(dom.Realm);
            Then(dom, cancelled, _ => c.Resolve(Result(dom, value, true)), e => c.Reject(e));
            return new JsValue(c.Promise);
        });
        return iterator;
    }

    /// <summary>"ReadableStreamDefaultReaderRelease" (§4.4): pending reads and <c>closed</c> rejected, the stream unlocked.</summary>
    internal static void Release(DomRealm dom, ReaderNative reader)
    {
        if (reader.Stream is not { } stream)
            return;
        JsValue error = TypeError(dom, "The reader was released.");
        if (stream.State != "readable" || reader.Closed == null)
            reader.Closed = Promises.NewPromiseCapability(dom.Realm);
        reader.Closed.Reject(error);
        // The closed promise is marked handled (§4.4, "ReadableStreamReaderGenericRelease"): a reaction that does nothing.
        Promises.PerformPromiseThen((PromiseObject)reader.Closed.Promise, static _ => { }, static _ => { });
        while (reader.ReadRequests.Count > 0)
            reader.ReadRequests.Dequeue().Error(error);
        (stream.Reader, reader.Stream) = (null, null);
    }

    /// <summary>Reads every chunk of <paramref name="stream"/> as bytes (each must be a Uint8Array), for a body consumed whole.</summary>
    internal static void ReadAllBytes(DomRealm dom, ReadableStreamNative stream, Action<byte[]> done, Action<JsValue> failed)
    {
        ReaderNative reader;
        try
        {
            reader = Acquire(dom, stream);
        }
        catch (JsException e)
        {
            failed(e.GetValue(dom.Realm));
            return;
        }
        var bytes = new MemoryStream();
        void Next() => Read(dom, reader, chunk =>
        {
            if (chunk.O is not TypedArrayObject { Kind: TypedArrayKind.Uint8 } u)
            {
                failed(TypeError(dom, "A body's chunk is not a Uint8Array."));
                return;
            }
            bytes.Write(u.Bytes);
            Next();
        }, () => done(bytes.ToArray()), failed);
        Next();
    }
}

public static class ReadableStreamDefaultControllerImpl
{
    public static double? get_desiredSize(DomRealm dom, StreamControllerNative self) => ReadableStreamImpl.DesiredSize(self);

    public static void close(DomRealm dom, StreamControllerNative self)
    {
        if (self.CloseRequested || self.Stream.State != "readable")
            throw JsException.TypeError("The stream is not in a state that permits close.");
        ReadableStreamImpl.Close(dom, self);
    }

    public static void enqueue(DomRealm dom, StreamControllerNative self, JsValue chunk)
    {
        if (self.CloseRequested || self.Stream.State != "readable")
            throw JsException.TypeError("The stream is not in a state that permits enqueue.");
        ReadableStreamImpl.Enqueue(dom, self, chunk);
    }

    public static void error(DomRealm dom, StreamControllerNative self, JsValue e) => ReadableStreamImpl.Error(dom, self, e);
}

public static class ReadableStreamDefaultReaderImpl
{
    public static ReaderNative Construct(DomRealm dom, ReadableStreamNative stream)
    {
        if (stream.Reader != null)
            throw JsException.TypeError("Failed to construct 'ReadableStreamDefaultReader': the stream is locked.");
        var reader = new ReaderNative();
        ReadableStreamImpl.Attach(dom, reader, stream);
        return reader;
    }

    public static JsValue read(DomRealm dom, ReaderNative self)
    {
        PromiseCapability c = Promises.NewPromiseCapability(dom.Realm);
        if (self.Stream == null)
        {
            c.Reject(JsException.TypeError("The reader is released.").GetValue(dom.Realm));
            return new JsValue(c.Promise);
        }
        ReadableStreamImpl.Read(dom, self, chunk => c.Resolve(Result(dom, chunk, false)), () => c.Resolve(Result(dom, JsValue.Undefined, true)), e => c.Reject(e));
        return new JsValue(c.Promise);
    }

    private static JsValue Result(DomRealm dom, JsValue value, bool done)
    {
        JsObject o = dom.Realm.NewObject();
        o.CreateDataProperty("value", value);
        o.CreateDataProperty("done", done ? JsValue.True : JsValue.False);
        return new JsValue(o);
    }

    public static void releaseLock(DomRealm dom, ReaderNative self) => ReadableStreamImpl.Release(dom, self);
}

public static class ReadableStreamGenericReaderImpl
{
    public static JsValue get_closed(DomRealm dom, ReaderNative self) => self.Closed == null ? JsValue.Undefined : new JsValue(self.Closed.Promise);

    public static JsValue cancel(DomRealm dom, ReaderNative self, JsValue reason)
    {
        if (self.Stream == null)
        {
            PromiseCapability c = Promises.NewPromiseCapability(dom.Realm);
            c.Reject(JsException.TypeError("The reader is released.").GetValue(dom.Realm));
            return new JsValue(c.Promise);
        }
        return ReadableStreamImpl.Cancel(dom, self.Stream, reason);
    }
}
