namespace Agash.StreamTransport.Windows.Native;

/// <summary>What Windows lets this application use, as its privacy settings and its questions to the user decided.</summary>
internal enum AppAccess
{
    /// <summary>The system or a policy refuses it.</summary>
    DeniedBySystem,

    /// <summary>Windows decides for desktop applications together, and states nothing about this one.</summary>
    NotDeclared,

    /// <summary>The user refused it.</summary>
    DeniedByUser,

    /// <summary>The user has not been asked; the first use asks.</summary>
    NotAsked,

    /// <summary>It may be used.</summary>
    Allowed,
}
