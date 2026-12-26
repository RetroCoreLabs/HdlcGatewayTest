// CONTROL REQUEST - one request to the firmware and the reply chunks that answer it.
// SPDX-License-Identifier: MIT
// Copyright (c) 1985-2026 Ronny Hansen

using System.Diagnostics;
using System.Text;

namespace HdlcGatewayTest.Core;

/// <summary>How a request ended.</summary>
public enum ControlRequestState
{
    /// <summary>Sent, no final chunk yet.</summary>
    Pending,

    /// <summary>The LAST chunk arrived and every chunk before it was seen.</summary>
    Completed,

    /// <summary>The LAST chunk arrived with the ERROR flag, or a NAK answered the request.</summary>
    Failed,

    /// <summary>The LAST chunk arrived but a chunk before it was missing (dropped on the USB path).</summary>
    Incomplete,

    /// <summary>No final chunk within the time the caller allowed.</summary>
    TimedOut,
}

/// <summary>
/// One request sent by <see cref="GatewayConsole"/>: collects the REPLY chunks with its id in
/// order, checks the chunk counter for gaps, and completes on the LAST flag. Wait with
/// <see cref="Wait"/> or <see cref="Completion"/>.
/// </summary>
public sealed class ControlRequest
{
    private readonly StringBuilder _text = new StringBuilder();
    private readonly TaskCompletionSource<ControlRequestState> _completion =
        new TaskCompletionSource<ControlRequestState>(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly object _lock = new object();
    private readonly long _sentAt = Stopwatch.GetTimestamp();
    private int _expectedChunk;
    private bool _gap;
    private byte[]? _payload;

    /// <summary>
    /// How long a reply that has begun is waited for, counted from the request: 30 s. The
    /// firmware sends the first chunk of a slow command at once (WIFI SCAN listens for seconds,
    /// up to about 20), so a chunk in hand means it is working on the rest (control-frames.md,
    /// "Replies in chunks").
    /// </summary>
    public const int DefaultBegunMilliseconds = 30000;

    internal ControlRequest(byte id, ControlFrameType type, int begunMilliseconds = DefaultBegunMilliseconds)
    {
        Id = id;
        Type = type;
        BegunMilliseconds = begunMilliseconds;
    }

    /// <summary>How long this request is waited for once its reply has begun; see <see cref="DefaultBegunMilliseconds"/>.</summary>
    public int BegunMilliseconds { get; }

    /// <summary>True once a REPLY chunk that is not the last one has arrived.</summary>
    public bool Begun { get; private set; }

    /// <summary>The request id the firmware copies into its replies.</summary>
    public byte Id { get; }

    /// <summary>What was sent.</summary>
    public ControlFrameType Type { get; }

    /// <summary>Current state.</summary>
    public ControlRequestState State { get; private set; } = ControlRequestState.Pending;

    /// <summary>The reply text collected so far (all chunks, in order).</summary>
    public string Text
    {
        get
        {
            lock (_lock)
            {
                return _text.ToString();
            }
        }
    }

    /// <summary>The raw payload of the final frame (HELLO_REPLY, NAK), or null.</summary>
    public byte[]? Payload => _payload;

    /// <summary>NAK reason when the firmware refused the request, or null.</summary>
    public NakReason? Nak { get; private set; }

    /// <summary>Completes with the final state. Never faults.</summary>
    public Task<ControlRequestState> Completion => _completion.Task;

    /// <summary>
    /// How much longer this request is worth waiting for. The ONE rule every wait uses: the
    /// caller's time counts until the first chunk; once the reply has begun the firmware is
    /// working on it, and the wait runs to <see cref="BegunMilliseconds"/> from the request
    /// (or the caller's time, when that is longer).
    /// </summary>
    /// <param name="milliseconds">How long the caller allows for a reply to begin, from the request.</param>
    /// <returns>Milliseconds left; 0 when the time is up or the request has ended.</returns>
    public int MillisecondsLeft(int milliseconds)
    {
        if (State != ControlRequestState.Pending)
        {
            return 0;
        }
        long limit = Begun ? Math.Max(milliseconds, BegunMilliseconds) : milliseconds;
        long gone = (Stopwatch.GetTimestamp() - _sentAt) * 1000 / Stopwatch.Frequency;
        return gone >= limit ? 0 : (int)(limit - gone);
    }

    /// <summary>
    /// Wait for the request to end.
    /// </summary>
    /// <param name="milliseconds">How long at most for the reply to begin; see <see cref="MillisecondsLeft"/>.</param>
    /// <returns>The final state; <see cref="ControlRequestState.TimedOut"/> when time ran out.</returns>
    public ControlRequestState Wait(int milliseconds)
    {
        int left = MillisecondsLeft(milliseconds);
        while (left > 0)
        {
            _completion.Task.Wait(left);
            left = MillisecondsLeft(milliseconds);
        }
        MarkTimedOut();
        return State;
    }

    /// <summary>
    /// <see cref="Wait"/> without holding a thread.
    /// </summary>
    /// <param name="milliseconds">How long at most for the reply to begin; see <see cref="MillisecondsLeft"/>.</param>
    /// <returns>The final state; <see cref="ControlRequestState.TimedOut"/> when time ran out.</returns>
    public async Task<ControlRequestState> WaitAsync(int milliseconds)
    {
        int left = MillisecondsLeft(milliseconds);
        while (left > 0)
        {
            await Task.WhenAny(_completion.Task, Task.Delay(left)).ConfigureAwait(false);
            left = MillisecondsLeft(milliseconds);
        }
        MarkTimedOut();
        return State;
    }

    /// <summary>Mark the request as timed out; later chunks are ignored. Idempotent.</summary>
    public void MarkTimedOut()
    {
        lock (_lock)
        {
            if (State == ControlRequestState.Pending)
            {
                State = ControlRequestState.TimedOut;
                _completion.TrySetResult(State);
            }
        }
    }

    internal void OnFrame(in ControlFrameHeader header, ReadOnlySpan<byte> payload)
    {
        lock (_lock)
        {
            if (State != ControlRequestState.Pending)
            {
                return;
            }
            if (header.Type == ControlFrameType.Nak)
            {
                Nak = payload.Length > 0 ? (NakReason)payload[0] : NakReason.Refused;
                _payload = payload.ToArray();
                if (payload.Length > 1)
                {
                    _text.Append(Encoding.UTF8.GetString(payload.Slice(1)));
                }
                Finish(ControlRequestState.Failed);
                return;
            }
            if (header.Type == ControlFrameType.HelloReply || header.Type == ControlFrameType.StateReply)
            {
                _payload = payload.ToArray();
                Finish(ControlRequestState.Completed);
                return;
            }
            if (header.Type != ControlFrameType.Reply)
            {
                return;
            }
            if (header.Chunk != _expectedChunk)
            {
                _gap = true;
            }
            _expectedChunk = (header.Chunk + 1) & 0x0F;
            _text.Append(Encoding.UTF8.GetString(payload));
            Begun = true;
            if (header.IsLast)
            {
                _payload = payload.ToArray();
                if (header.IsError)
                {
                    Finish(ControlRequestState.Failed);
                }
                else
                {
                    Finish(_gap ? ControlRequestState.Incomplete : ControlRequestState.Completed);
                }
            }
        }
    }

    private void Finish(ControlRequestState state)
    {
        State = state;
        _completion.TrySetResult(state);
    }
}
