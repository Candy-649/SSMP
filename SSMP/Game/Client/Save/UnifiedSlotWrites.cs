namespace SSMP.Game.Client.Save;

internal sealed class UnifiedSlotWrites {
    internal sealed record Ticket(UnifiedSlotWrites Owner, long Sequence, long Checkpoint, long GuestGeneration);

    private long _sequence;
    private long _published;
    private long _checkpoint;
    private long _guestGeneration;
    private long? _capture;

    internal Ticket Issue() => new(this, ++_sequence, _checkpoint, _guestGeneration);
    internal void Checkpoint() => _checkpoint = ++_sequence;
    internal void Capture() => _capture = _sequence;
    internal bool CaptureIsCurrent => _capture == _sequence;

    internal void Join(long generation) {
        _guestGeneration = generation;
        _checkpoint = 0;
    }

    internal bool CanWrite(Ticket ticket) => ticket.Owner == this && ticket.Sequence >= _published;

    internal bool MovesCheckpoint(Ticket ticket) => _checkpoint > 0 && ticket.Checkpoint == _checkpoint;

    internal void Published(Ticket ticket) {
        if (ticket.Sequence > _published) _published = ticket.Sequence;
        if (MovesCheckpoint(ticket)) _checkpoint = 0;
    }

    internal void Reset() {
        _published = ++_sequence;
        _capture = null;
        Join(0);
    }
}
