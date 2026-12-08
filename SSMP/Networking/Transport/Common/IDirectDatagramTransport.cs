namespace SSMP.Networking.Transport.Common;

internal interface IDirectDatagramTransport {
    int ActiveDatagramLimit { get; }
}
