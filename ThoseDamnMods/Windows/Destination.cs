namespace ThoseDamnMods.Windows;

/// <summary>Somewhere in the window a button can send you. One name per thing you can look at.</summary>
//
// Named as destinations rather than tabs because two of them live inside another tab. The window
// knows which top-level tab each one is under; nothing else has to.
public enum Destination
{
    StartHere,
    AllMods,
    SafeToDelete,
    NotInUse,
    Duplicates,
    SpareFiles,
    SortIntoFolders,
    Outfits,
    SinceLastScan,
    Problems,
}
