/// <summary>What happens to a machine's addresses in the middle of a run.</summary>
internal enum AddressChange
{
    /// <summary>Nothing.</summary>
    None,

    /// <summary>The publisher's only address goes and another comes, as when it joins another Wi-Fi network.</summary>
    PublisherMoves,

    /// <summary>The same for one of the viewers.</summary>
    ViewerMoves,

    /// <summary>The publisher has two addresses and loses the one in use.</summary>
    PublisherLosesOne,

    /// <summary>The publisher has a cable and Wi-Fi, and the cable is pulled.</summary>
    PublisherLosesLink,

    /// <summary>The same for one of the viewers.</summary>
    ViewerLosesLink,
}
