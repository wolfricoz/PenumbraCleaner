namespace ThoseDamnMods.Models;

/// <summary>Penumbra's own error codes, as returned over IPC.</summary>
public enum PenumbraEc
{
    Success = 0,
    NothingChanged = 1,
    CollectionMissing = 2,
    ModMissing = 3,
    OptionGroupMissing = 4,
    OptionMissing = 5,
    CharacterCollectionExists = 6,
    LowerPriority = 7,
    InvalidGamePath = 8,
    FileMissing = 9,
    InvalidManipulation = 10,
    InvalidArgument = 11,
    PathRenameFailed = 12,
    CollectionExists = 13,
    AssignmentCreationDisallowed = 14,
    AssignmentDeletionDisallowed = 15,
    InvalidIdentifier = 16,
    SystemDisposed = 17,
    AssignmentDeletionFailed = 18,
    TemporarySettingDisallowed = 19,
    TemporarySettingImpossible = 20,
    InvalidCredentials = 21,
    CollectionInactive = 22,
    UnknownError = 255,
}

/// <summary>Which kind of item a mod changes, as Penumbra reports it.</summary>
public enum ChangedItemIcon : uint
{
    None = 0,
    Unknown = 1,
    Head = 2,
    Body = 3,
    Hands = 4,
    Legs = 5,
    Feet = 6,
    Ears = 7,
    Neck = 8,
    Wrists = 9,
    Finger = 10,
    Mainhand = 11,
    Offhand = 12,
    Customization = 13,
    Monster = 14,
    Demihuman = 15,
    Action = 16,
    Emote = 17,
}

/// <summary>Tabs of Penumbra's main window, for focusing it on a mod.</summary>
public enum PenumbraTab
{
    None = -1,
    Settings = 0,
    Mods = 1,
    Collections = 2,
    ChangedItems = 3,
    EffectiveChanges = 4,
    ResourceWatcher = 5,
    Debug = 6,
    ResourceManager = 7,
    OnScreen = 8,
    Messages = 9,
    Management = 10,
}

/// <summary>Whether Penumbra is there, awake, and speaking a version we understand.</summary>
public enum PenumbraState
{
    Missing,
    LoadedButDisabled,
    VersionMismatch,
    Ready,
}

/// <summary>What a mod mostly changes. Our own categorisation, not Penumbra's.</summary>
public enum ModCategory
{
    Unknown,
    Gear,
    Weapon,
    Hair,
    Face,
    Tail,
    Ears,
    Skeleton,
    Customisation,
    Monster,
    Demihuman,
    Animation,
    Metadata,
    Housing,
    Environment,
    UiIcon,
    Ui,
    Vfx,
    Audio,
    Font,
    Shader,
    Swap,
}

/// <summary>Which folder tree to file mods into. Only one can be active at a time.</summary>
public enum SortScheme
{
    Author,
    Added,
    Type,
    Collection,
}

/// <summary>How completely we managed to read a mod off disk.</summary>
public enum Completeness
{
    Complete,
    PartiallyRead,
    Unreadable,
}

/// <summary>What the untyped GetChangedItems payload turned out to be.</summary>
public enum ChangedItemsStrategy
{
    Unprobed = 0,
    DirectNumber = 1,
    NamedMember = 2,
    TupleItem1 = 3,
    JsonToken = 4,
    Unreadable = 5,
}

/// <summary>Which stage of a scan is running, for the progress bar.</summary>
public enum AnalysisStage
{
    Idle,
    AskingPenumbra,
    ReadingDisk,
    ReadingLocalData,
    Hashing,
    Sweeping,
    Working,
    Done,
    Cancelled,
    Failed,
}

/// <summary>How long ago a mod arrived, in coarse bands rather than exact days.</summary>
//
// Deliberately coarse. "Three months old" is a thing someone can act on; "ninety-four days old" is
// a number they then have to interpret. The exact date is still on the row for anyone who wants it.
public enum AgeBucket
{
    Unknown,
    ThisWeek,
    ThisMonth,
    ThreeMonths,
    SixMonths,
    ThisYear,
    OverAYear,
    OverTwoYears,
}

/// <summary>Whether a mod is in service, idle, or only on in a collection nothing uses.</summary>
//
// Two tiers rather than one. Disabled everywhere is a fact. Enabled only in a collection that is
// not assigned to anything is a judgement — true in effect, but a collection can be unassigned
// because its owner is between characters, so it is reported and never selected in bulk.
public enum UnusedTier
{
    Used,
    OnlyInUnassigned,
    DisabledEverywhere,
}

/// <summary>Why a collection counts as reachable by the game, or does not.</summary>
public enum CollectionUse
{
    Unassigned,
    Assigned,
    InheritedByAssigned,
    SelectedInPenumbra,
}

/// <summary>How reading Penumbra's local database went, and why when it did not.</summary>
public enum LocalDataOutcome
{
    Ok,
    NoConfigFolder,
    FileMissing,
    CopyFailed,
    OpenFailed,
    LibraryMissing,
    Empty,
}

/// <summary>What TrySetMod's undocumented bool actually controls, once probed.</summary>
public enum TrySetModMeaning
{
    Unknown = 0,
    Enabled = 1,
    Inherit = 2,
}
