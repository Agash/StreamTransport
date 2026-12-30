using System.Collections.Immutable;
using Agash.StreamTransport.WebRtc.Ice;
using Dtls.Core;

namespace Agash.StreamTransport.WebRtc.Sdp;

/// <summary>
/// A part of a description being read: the session's own lines, or one media description's. Both carry the
/// attributes here, and what the session says holds for every media description that does not say otherwise.
/// </summary>
internal abstract class SdpSection
{
    private SdpBandwidth _bandwidth;

    public string? IceUfrag { get; private set; }

    public string? IcePwd { get; private set; }

    public IceOptions? IceOptions { get; private set; }

    public ImmutableArray<DtlsFingerprint>.Builder Fingerprints { get; } =
        ImmutableArray.CreateBuilder<DtlsFingerprint>();

    /// <summary>Gets the DTLS role; null when none is stated, or one DTLS does not use.</summary>
    public SdpSetup? Setup { get; private set; }

    public bool SetupSeen { get; private set; }

    /// <summary>Gets the direction (RFC 8866 section 6.7); null when none is stated.</summary>
    public SdpDirection? Direction { get; private set; }

    /// <summary>Gets a value indicating whether <c>a=cryptex</c> is stated (RFC 9335 section 4).</summary>
    public bool Cryptex { get; private set; }

    public ImmutableArray<SdpExtension>.Builder Extensions { get; } =
        ImmutableArray.CreateBuilder<SdpExtension>();

    public bool ExtmapAllowMixed { get; private set; }

    public List<IceCandidate> Candidates { get; } = [];

    public List<string> IgnoredCandidates { get; } = [];

    /// <summary>Gets a value indicating whether no more candidates follow (RFC 8840 section 8).</summary>
    public bool EndOfCandidates { get; private set; }

    public SdpBandwidth Bandwidth => _bandwidth;

    /// <summary>Gets a value indicating whether this is the session's part.</summary>
    protected abstract bool IsSession { get; }

    /// <summary>
    /// Reads a <c>b=</c> value. RFC 8829 section 5.10: a malformed or negative one fails the description; an
    /// unknown type, and AS for the session, is ignored.
    /// </summary>
    /// <param name="value">The value.</param>
    /// <returns>False when it is malformed.</returns>
    public bool TryApplyBandwidth(string value) =>
        SdpAttributes.TryApplyBandwidth(value, ref _bandwidth, IsSession);

    /// <summary>Reads an attribute; an unknown one is ignored.</summary>
    /// <param name="name">Its name.</param>
    /// <param name="value">Its value; empty for a property attribute.</param>
    public virtual void Apply(string name, string value)
    {
        switch (name)
        {
            case "ice-ufrag":
                IceUfrag = value;
                break;
            case "ice-pwd":
                IcePwd = value;
                break;
            case "ice-options":
                IceOptions = IceOptionsText.Parse(value);
                break;
            case "fingerprint":
                // A fingerprint with a hash function this reader cannot verify (MD5, MD2, an unknown token) is
                // left out; one of the others has to match (RFC 8122 section 5).
                if (DtlsFingerprint.TryParse(value, out DtlsFingerprint fingerprint))
                {
                    Fingerprints.Add(fingerprint);
                }

                break;
            case "setup":
                Setup = SdpAttributes.ParseSetup(value);
                SetupSeen = true;
                break;
            case "sendrecv":
                Direction = SdpDirection.SendRecv;
                break;
            case "sendonly":
                Direction = SdpDirection.SendOnly;
                break;
            case "recvonly":
                Direction = SdpDirection.RecvOnly;
                break;
            case "inactive":
                Direction = SdpDirection.Inactive;
                break;
            case "cryptex":
                Cryptex = true;
                break;
            case "extmap":
                if (SdpAttributes.ParseExtmap(value) is { } extension)
                {
                    Extensions.Add(extension);
                }

                break;
            case "extmap-allow-mixed":
                ExtmapAllowMixed = true;
                break;
            case "candidate":
                ReadCandidate($"candidate:{value}");
                break;
            case "end-of-candidates":
                EndOfCandidates = true;
                break;
            default:
                // RFC 8866 section 5.13: an attribute that is not understood is ignored.
                break;
        }
    }

    private void ReadCandidate(string candidate)
    {
        if (IceCandidate.TryParse(candidate, out IceCandidate parsed))
        {
            Candidates.Add(parsed);
        }
        else
        {
            IgnoredCandidates.Add(candidate);
        }
    }
}
