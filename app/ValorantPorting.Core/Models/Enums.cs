using System;
using System.ComponentModel;

namespace ValorantPorting.Core.Models;

public enum EAssetType
{
    [Description("Characters")] Character,
    [Description("Weapons")] Weapon,
    [Description("Melee")] Melee,
    [Description("Gunbuddies")] GunBuddy,
    [Description("Maps")] Map, // tab order: the category tab index is cast to this enum
    [Description("Sprays")] Spray,
    [Description("Abilities Props")] AbilityProp,
    [Description("Mesh")] Mesh,
    [Description("Props")] Prop,
    [Description("Animations")] Animation,
    [Description("Flex")] Flex,
    [Description("Audio")] Audio,
    [Description("Player cards")] Card
}

public enum ECharacterPerspective
{
    // Kept for deserializing older settings; it is not offered in the UI.
    [Description("Both")]
    Both,
    [Description("First person")]
    FirstPerson,
    [Description("Third person")]
    ThirdPerson
}

public enum ECharacterRig
{
    [Description("Normal rig")]
    Normal,
    [Description("Tasty rig")]
    Tasty
}

/// <summary>Where the game files are read from.</summary>
public enum EGameSource
{
    // An installed game, read from its Paks folder.
    [Description("Installed game")]
    Installed,
    // The live release streamed from Riot's CDN; only what is opened is downloaded, and cached for a week.
    [Description("Online")]
    Online
}

public enum EAppLanguage
{
    [Description("English")]
    English,
    [Description("Français")]
    French,
    [Description("Deutsch")]
    German,
    [Description("Español")]
    Spanish,
    [Description("Italiano")]
    Italian,
    [Description("Português (Brasil)")]
    PortugueseBrazil
}

/// <summary>Optional parts of a map export. The playable map itself is always included.</summary>
[Flags]
public enum EMapParts
{
    None = 0,
    Background = 1, // vista levels around the playable area and the sky dome
    NoLights = 4, NoMaterials = 8, NoFoliage = 16, KeepHelpers = 32,
    Effects = 2 // particle sprites, light shafts, smoke cards
}

