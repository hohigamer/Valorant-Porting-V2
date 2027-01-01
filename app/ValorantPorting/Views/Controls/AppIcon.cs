using System;
using System.Collections.Generic;
using System.Windows;
using System.Windows.Documents;
using System.Windows.Media;

namespace ValorantPorting.Views.Controls;

public enum IconKind { Home, Activity, Help, Assets, Files, Blender, Settings, Agent, Weapon, Melee, Buddy, Flex, Map, Spray, Ability, Shuffle, Sort, SortDescending, Close, ArrowRight, Gear, Text, Star, More, ChevronLeft, ChevronRight, Prop, Discord, Queue, Storage, Animation, Export, Globe, Rig, Palette, Pause, Play, Retry, Stop, Plus, Copy, Light, Backdrop, Recenter, Compare, Camera, Audio, Card, Alert, Lock }

/// <summary>
/// Resource and brand silhouettes use the same 24-unit grid as the outline controls.
/// </summary>
public sealed class AppIcon : FrameworkElement
{
    public static readonly DependencyProperty KindProperty = DependencyProperty.Register(nameof(Kind), typeof(IconKind), typeof(AppIcon), new FrameworkPropertyMetadata(IconKind.Home, FrameworkPropertyMetadataOptions.AffectsRender));
    public static readonly DependencyProperty ForegroundProperty = TextElement.ForegroundProperty.AddOwner(typeof(AppIcon), new FrameworkPropertyMetadata(Brushes.White, FrameworkPropertyMetadataOptions.Inherits | FrameworkPropertyMetadataOptions.AffectsRender));
    public IconKind Kind { get => (IconKind)GetValue(KindProperty); set => SetValue(KindProperty, value); }
    public Brush Foreground { get => (Brush)GetValue(ForegroundProperty); set => SetValue(ForegroundProperty, value); }

    private const double Stroke = 1.8, TintOpacity = .18;

    private static readonly Dictionary<IconKind, (Geometry Line, Geometry? Tint, bool Filled)> Shapes = new()
    {
        [IconKind.Home] = Icon("M4.5,9.8 L12,4 L19.5,9.8 L19.5,18.5 Q19.5,20 18,20 L6,20 Q4.5,20 4.5,18.5 Z M10,20 L10,15.5 Q10,14.5 11,14.5 L13,14.5 Q14,14.5 14,15.5 L14,20",
            "M4.5,9.8 L12,4 L19.5,9.8 L19.5,18.5 Q19.5,20 18,20 L6,20 Q4.5,20 4.5,18.5 Z"),
        [IconKind.Activity] = Icon("M3,12.5 L6.8,12.5 L9.4,5.5 L14.6,19 L17.2,12.5 L21,12.5"),
        [IconKind.Help] = Icon("M20.5,12 A8.5,8.5 0 1 1 3.5,12 A8.5,8.5 0 1 1 20.5,12 M9.6,9.6 C9.6,6.9 14.4,6.9 14.4,9.6 C14.4,11.5 12,11.6 12,13.6 M12,16.6 L12,16.7",
            "M20.5,12 A8.5,8.5 0 1 1 3.5,12 A8.5,8.5 0 1 1 20.5,12"),
        [IconKind.Prop] = Glyph("M12 1L21 5.8L12 10.5L3 5.8Z M2 7.5L11 12.2V22.5L2 17.5Z M13 12.2L22 7.5V17.5L13 22.5Z"),
        [IconKind.Files] = Icon("M3.5,7 Q3.5,5 5.5,5 L9.2,5 Q10,5 10.5,5.6 L11.8,7.2 L18.5,7.2 Q20.5,7.2 20.5,9.2 L20.5,17 Q20.5,19 18.5,19 L5.5,19 Q3.5,19 3.5,17 Z M3.5,10.5 L20.5,10.5",
            "M3.5,10.5 L20.5,10.5 L20.5,17 Q20.5,19 18.5,19 L5.5,19 Q3.5,19 3.5,17 Z"),
        // Simple Icons (CC0), https://github.com/simple-icons/simple-icons/tree/develop/icons
        // These two brand marks use their native filled 24-unit outlines.
        [IconKind.Blender] = Glyph("F1 M12.51 13.214c.046-.8.438-1.506 1.03-2.006a3.424 3.424 0 0 1 2.212-.79c.85 0 1.631.3 2.211.79.592.5.983 1.206 1.028 2.005.045.823-.285 1.586-.865 2.153a3.389 3.389 0 0 1-2.374.938 3.393 3.393 0 0 1-2.376-.938c-.58-.567-.91-1.33-.865-2.152M7.35 14.831c.006.314.106.922.256 1.398a7.372 7.372 0 0 0 1.593 2.757 8.227 8.227 0 0 0 2.787 2.001 8.947 8.947 0 0 0 3.66.76 8.964 8.964 0 0 0 3.657-.772 8.285 8.285 0 0 0 2.785-2.01 7.428 7.428 0 0 0 1.592-2.762 6.964 6.964 0 0 0 .25-3.074 7.123 7.123 0 0 0-1.016-2.779 7.764 7.764 0 0 0-1.852-2.043h.002L13.566 2.55l-.02-.015c-.492-.378-1.319-.376-1.86.002-.547.382-.609 1.015-.123 1.415l-.001.001 3.126 2.543-9.53.01h-.013c-.788.001-1.545.518-1.695 1.172-.154.665.38 1.217 1.2 1.22V8.9l4.83-.01-8.62 6.617-.034.025c-.813.622-1.075 1.658-.563 2.313.52.667 1.625.668 2.447.004L7.414 14s-.069.52-.063.831zm12.09 1.741c-.97.988-2.326 1.548-3.795 1.55-1.47.004-2.827-.552-3.797-1.538a4.51 4.51 0 0 1-1.036-1.622 4.282 4.282 0 0 1 .282-3.519 4.702 4.702 0 0 1 1.153-1.371c.942-.768 2.141-1.183 3.396-1.185 1.256-.002 2.455.41 3.398 1.175.48.391.87.854 1.152 1.367a4.28 4.28 0 0 1 .522 1.706 4.236 4.236 0 0 1-.239 1.811 4.54 4.54 0 0 1-1.035 1.626"),
        [IconKind.Discord] = Glyph("F1 M20.317 4.3698a19.7913 19.7913 0 00-4.8851-1.5152.0741.0741 0 00-.0785.0371c-.211.3753-.4447.8648-.6083 1.2495-1.8447-.2762-3.68-.2762-5.4868 0-.1636-.3933-.4058-.8742-.6177-1.2495a.077.077 0 00-.0785-.037 19.7363 19.7363 0 00-4.8852 1.515.0699.0699 0 00-.0321.0277C.5334 9.0458-.319 13.5799.0992 18.0578a.0824.0824 0 00.0312.0561c2.0528 1.5076 4.0413 2.4228 5.9929 3.0294a.0777.0777 0 00.0842-.0276c.4616-.6304.8731-1.2952 1.226-1.9942a.076.076 0 00-.0416-.1057c-.6528-.2476-1.2743-.5495-1.8722-.8923a.077.077 0 01-.0076-.1277c.1258-.0943.2517-.1923.3718-.2914a.0743.0743 0 01.0776-.0105c3.9278 1.7933 8.18 1.7933 12.0614 0a.0739.0739 0 01.0785.0095c.1202.099.246.1981.3728.2924a.077.077 0 01-.0066.1276 12.2986 12.2986 0 01-1.873.8914.0766.0766 0 00-.0407.1067c.3604.698.7719 1.3628 1.225 1.9932a.076.076 0 00.0842.0286c1.961-.6067 3.9495-1.5219 6.0023-3.0294a.077.077 0 00.0313-.0552c.5004-5.177-.8382-9.6739-3.5485-13.6604a.061.061 0 00-.0312-.0286zM8.02 15.3312c-1.1825 0-2.1569-1.0857-2.1569-2.419 0-1.3332.9555-2.4189 2.157-2.4189 1.2108 0 2.1757 1.0952 2.1568 2.419 0 1.3332-.9555 2.4189-2.1569 2.4189zm7.9748 0c-1.1825 0-2.1569-1.0857-2.1569-2.419 0-1.3332.9554-2.4189 2.1569-2.4189 1.2108 0 2.1757 1.0952 2.1568 2.419 0 1.3332-.946 2.4189-2.1568 2.4189Z"),
        [IconKind.Animation] = Glyph("M2 5L7 4L5 8.5L2.7 9Z M9 3.6L14 2.6L12 7.1L7 8.1Z M16 2.2L21 1.2L21.8 5.2L14 6.7Z M2.7 10H22V20L20 22H2.7Z M10 12L16.5 16L10 20Z"),
        [IconKind.Export] = Icon("M12,14.5 L12,4 M7.5,8.5 L12,4 L16.5,8.5 M4.5,13.5 L4.5,18 Q4.5,20 6.5,20 L17.5,20 Q19.5,20 19.5,18 L19.5,13.5"),
        [IconKind.Globe] = Icon("M22 12A10 10 0 1 1 2 12A10 10 0 1 1 22 12 M2 12H22 M12 2C6 7 6 17 12 22C18 17 18 7 12 2Z"),
        [IconKind.Rig] = Icon("M14.5 5A2.5 2.5 0 1 1 9.5 5A2.5 2.5 0 1 1 14.5 5 M2 9.5H22 M12 9.5V14L6.5 21 M12 14L17.5 21"),
        [IconKind.Palette] = Icon("M12 2A10 10 0 0 0 12 22C17 22 11 16 16 16H18C24 16 23 2 12 2Z M7 11H7.5 M10 7H10.5 M15 7H15.5 M18 11H18.5 M8.5 16H9"),
        [IconKind.Assets] = Icon("M3 3H10V10H3Z M14 3H21V10H14Z M3 14H10V21H3Z M14 14H21V21H14Z"),
        [IconKind.Settings] = Icon("M4,7 L7,7 M11,7 L20,7 M4,12 L13,12 M17,12 L20,12 M4,17 L6,17 M10,17 L20,17 M11,7 A2,2 0 1 1 7,7 A2,2 0 1 1 11,7 M17,12 A2,2 0 1 1 13,12 A2,2 0 1 1 17,12 M10,17 A2,2 0 1 1 6,17 A2,2 0 1 1 10,17",
            "M11,7 A2,2 0 1 1 7,7 A2,2 0 1 1 11,7 M17,12 A2,2 0 1 1 13,12 A2,2 0 1 1 17,12 M10,17 A2,2 0 1 1 6,17 A2,2 0 1 1 10,17"),
        [IconKind.Agent] = Glyph("M7 5L10 2H15L17.5 5.5L16.5 10L13.5 13H10.5L7.5 10Z M3 13L8 12L12 18L16 12L21 13L19 16L22 18V21H2V18L5 16Z"),
        [IconKind.Weapon] = Glyph("M2 6H4V4.5H6V6H19V4.5H21V6H23L22 10H16L14 14H9L7 20H1.5L5 11.5L2 10Z M10 10L9.5 12.5H13L14.2 10Z"),
        [IconKind.Melee] = Glyph("M8.5 12L17 3.5L22.5 1.5L21 8L13 16Z M5.5 11.5L12.5 18.5L11 20L8.5 17.5L4 22L1.5 19.5L6 15L4 13Z"),
        [IconKind.Buddy] = Glyph("M8 5A4 4 0 1 1 16 5A4 4 0 1 1 8 5Z M10 5A2 2 0 1 1 14 5A2 2 0 1 1 10 5Z M12 9L20 12V18L12 23L4 18V12Z M12 10.5L13.5 14L17 15.5L13.5 17L12 20.5L10.5 17L7 15.5L10.5 14Z"),
        [IconKind.Flex] = Glyph("F1 M6 2H18V9A6 6 0 0 1 6 9Z M2 4H6V6H4V8A2 2 0 0 0 6 10V12A4 4 0 0 1 2 8Z M18 4H22V8A4 4 0 0 1 18 12V10A2 2 0 0 0 20 8V6H18Z M10.5 14H13.5V19H10.5Z M7 19H17V22H7Z"),
        [IconKind.Audio] = Glyph("M2 8.5H6.5L12 3.5V20.5L6.5 15.5H2Z M15 7.8A4.6 4.6 0 0 1 15 16.2L14 14.6A2.8 2.8 0 0 0 14 9.4Z M17.6 4.3A8.8 8.8 0 0 1 17.6 19.7L16.6 18.2A7 7 0 0 0 16.6 5.8Z"),
        [IconKind.Map] = Glyph("M12 1.5A7 7 0 0 1 19 8.5Q19 12 12 19Q5 12 5 8.5A7 7 0 0 1 12 1.5Z M9.2 8.5A2.8 2.8 0 1 1 14.8 8.5A2.8 2.8 0 1 1 9.2 8.5Z M4 15H6.6L8.4 17H5.5L4.5 20H19.5L18.5 17H15.6L17.4 15H20L22.5 22H1.5Z"),
        [IconKind.Card] = Glyph("F1 M5 2H19V22H5Z M7 4V20H17V4Z M8 13L11 9L13.5 12L15 10.5L16 12V19H8Z M14 5.5A1.5 1.5 0 1 1 14 8.5A1.5 1.5 0 1 1 14 5.5Z"),
        [IconKind.Spray] = Glyph("M6 2H11V5H6Z M5 6H12L15 9H2Z M2 10.5H15V21L14 22H3L2 21Z M4 17L11 12H13L6 19H4Z M14 3H16V5H14Z M18 1H20V3H18Z M18 5H20V7H18Z M21 8H23V10H21Z"),
        [IconKind.Ability] = Glyph("M10 3L13 10L20 13L13 16L10 23L7 16L0.5 13L7 10Z M10 9L8.8 11.8L6 13L8.8 14.2L10 17L11.2 14.2L14 13L11.2 11.8Z M18 0.5L19.5 4L23 5.5L19.5 7L18 10.5L16.5 7L13 5.5L16.5 4Z M19 17L20 19L22 20L20 21L19 23L18 21L16 20L18 19Z"),
        [IconKind.Shuffle] = Icon("M3,7 L6.5,7 C11,7 13,17 17.5,17 L21,17 M18,14 L21,17 L18,20 M3,17 L6.5,17 C8.3,17 9.5,15.6 10.5,13.8 M13.5,10.2 C14.5,8.4 15.7,7 17.5,7 L21,7 M18,4 L21,7 L18,10"),
        [IconKind.Sort] = Icon("M7,4.5 L7,19.5 M3.8,16.3 L7,19.5 L10.2,16.3 M13,6.5 L16,6.5 M13,12 L18.5,12 M13,17.5 L21,17.5"),
        [IconKind.SortDescending] = Icon("M7,4.5 L7,19.5 M3.8,16.3 L7,19.5 L10.2,16.3 M13,6.5 L21,6.5 M13,12 L18.5,12 M13,17.5 L16,17.5"),
        [IconKind.Close] = Icon("M6.5,6.5 L17.5,17.5 M17.5,6.5 L6.5,17.5"),
        [IconKind.ArrowRight] = Icon("M4,12 L20,12 M14,6 L20,12 L14,18"),
        [IconKind.Gear] = Icon("M10.3,2.5 L13.7,2.5 L14.3,5.3 L16.4,6.5 L19.1,5.6 L20.8,8.5 L18.7,10.4 L18.7,13.6 L20.8,15.5 L19.1,18.4 L16.4,17.5 L14.3,18.7 L13.7,21.5 L10.3,21.5 L9.7,18.7 L7.6,17.5 L4.9,18.4 L3.2,15.5 L5.3,13.6 L5.3,10.4 L3.2,8.5 L4.9,5.6 L7.6,6.5 L9.7,5.3 Z M15,12 A3,3 0 1 1 9,12 A3,3 0 1 1 15,12"),
        [IconKind.Text] = Icon("M4,7 L4,4 L20,4 L20,7 M12,4 L12,20 M8.5,20 L15.5,20"),
        [IconKind.Star] = Icon("M12,3.8 L14.5,8.9 L20.1,9.7 L16,13.6 L17,19.2 L12,16.5 L7,19.2 L8,13.6 L3.9,9.7 L9.5,8.9 Z"),
        [IconKind.More] = Icon("M7,12 A1.2,1.2 0 1 1 4.6,12 A1.2,1.2 0 1 1 7,12 M13.2,12 A1.2,1.2 0 1 1 10.8,12 A1.2,1.2 0 1 1 13.2,12 M19.4,12 A1.2,1.2 0 1 1 17,12 A1.2,1.2 0 1 1 19.4,12"),
        [IconKind.ChevronLeft] = Icon("M14.5,6 L8.5,12 L14.5,18"),
        [IconKind.ChevronRight] = Icon("M9.5,6 L15.5,12 L9.5,18"),
        [IconKind.Pause] = Icon("M8.5,5.5 L8.5,18.5 M15.5,5.5 L15.5,18.5"),
        [IconKind.Play] = Icon("M7.5,5.5 L18.5,12 L7.5,18.5 Z"),
        [IconKind.Retry] = Icon("M20,12 A8,8 0 1 1 17.66,6.34 L20,8.5 M20,4 L20,8.5 L15.5,8.5"),
        [IconKind.Stop] = Icon("M7.5,6 L16.5,6 Q18,6 18,7.5 L18,16.5 Q18,18 16.5,18 L7.5,18 Q6,18 6,16.5 L6,7.5 Q6,6 7.5,6 Z"),
        [IconKind.Plus] = Icon("M12,5 L12,19 M5,12 L19,12"),
        [IconKind.Copy] = Icon("M9,9 L18.5,9 Q20,9 20,10.5 L20,18.5 Q20,20 18.5,20 L10.5,20 Q9,20 9,18.5 Z M15,9 L15,5.5 Q15,4 13.5,4 L5.5,4 Q4,4 4,5.5 L4,13.5 Q4,15 5.5,15 L9,15"),
        [IconKind.Light] = Icon("M16,12 A4,4 0 1 1 8,12 A4,4 0 1 1 16,12 M12,2.5 L12,4.5 M12,19.5 L12,21.5 M2.5,12 L4.5,12 M19.5,12 L21.5,12 M5.3,5.3 L6.7,6.7 M17.3,17.3 L18.7,18.7 M5.3,18.7 L6.7,17.3 M17.3,6.7 L18.7,5.3",
            "M16,12 A4,4 0 1 1 8,12 A4,4 0 1 1 16,12"),
        [IconKind.Backdrop] = Icon("M6,4 L18,4 Q20,4 20,6 L20,18 Q20,20 18,20 L6,20 Q4,20 4,18 L4,6 Q4,4 6,4 Z M4.6,19.4 L19.4,4.6",
            "M19.4,4.6 L20,6 L20,18 Q20,20 18,20 L6,20 L4.6,19.4 Z"),
        [IconKind.Recenter] = Icon("M4,8.5 L4,6 Q4,4 6,4 L8.5,4 M15.5,4 L18,4 Q20,4 20,6 L20,8.5 M20,15.5 L20,18 Q20,20 18,20 L15.5,20 M8.5,20 L6,20 Q4,20 4,18 L4,15.5 M14.5,12 A2.5,2.5 0 1 1 9.5,12 A2.5,2.5 0 1 1 14.5,12",
            "M14.5,12 A2.5,2.5 0 1 1 9.5,12 A2.5,2.5 0 1 1 14.5,12"),
        [IconKind.Compare] = Icon("M6,4.5 L18,4.5 Q20,4.5 20,6.5 L20,17.5 Q20,19.5 18,19.5 L6,19.5 Q4,19.5 4,17.5 L4,6.5 Q4,4.5 6,4.5 Z M12,4.5 L12,19.5",
            "M12,4.5 L6,4.5 Q4,4.5 4,6.5 L4,17.5 Q4,19.5 6,19.5 L12,19.5 Z"),
        [IconKind.Camera] = Icon("M4,9 Q4,7 6,7 L8,7 L9.5,5 L14.5,5 L16,7 L18,7 Q20,7 20,9 L20,17 Q20,19 18,19 L6,19 Q4,19 4,17 Z M15.5,12.8 A3.5,3.5 0 1 1 8.5,12.8 A3.5,3.5 0 1 1 15.5,12.8",
            "M15.5,12.8 A3.5,3.5 0 1 1 8.5,12.8 A3.5,3.5 0 1 1 15.5,12.8"),
        [IconKind.Queue] = Icon("M4,5 L16,5 M4,10.5 L16,10.5 M4,16 L10.5,16 M14.5,13.5 L19.5,16.3 L14.5,19.1 Z"),
        [IconKind.Alert] = Icon("M20.5,12 A8.5,8.5 0 1 1 3.5,12 A8.5,8.5 0 1 1 20.5,12 M12,7.5 L12,12.8 M12,16.4 L12,16.5",
            "M20.5,12 A8.5,8.5 0 1 1 3.5,12 A8.5,8.5 0 1 1 20.5,12"),
        [IconKind.Lock] = Icon("M7,11 L17,11 Q18.5,11 18.5,12.5 L18.5,18.5 Q18.5,20 17,20 L7,20 Q5.5,20 5.5,18.5 L5.5,12.5 Q5.5,11 7,11 Z M8.5,11 L8.5,8 A3.5,3.5 0 0 1 15.5,8 L15.5,11",
            "M7,11 L17,11 Q18.5,11 18.5,12.5 L18.5,18.5 Q18.5,20 17,20 L7,20 Q5.5,20 5.5,18.5 L5.5,12.5 Q5.5,11 7,11 Z"),
        [IconKind.Storage] = Icon("M3.5,14 L5.9,6.2 Q6.3,5 7.5,5 L16.5,5 Q17.7,5 18.1,6.2 L20.5,14 L20.5,17.5 Q20.5,19.5 18.5,19.5 L5.5,19.5 Q3.5,19.5 3.5,17.5 Z M3.5,14 L20.5,14 M16.5,16.8 L16.5,16.81")
    };

    private static (Geometry, Geometry?, bool) Icon(string line, string? tint = null) =>
        (Freeze(line), tint is null ? null : Freeze(tint), false);
    private static (Geometry, Geometry?, bool) Glyph(string shape) => (Freeze(shape), null, true);
    private static Geometry Freeze(string data) { var shape = Geometry.Parse(data); shape.Freeze(); return shape; }

    // Never ask for more than the explicit Width/Height: a larger desired size makes WPF offset the
    // icon and clip it to its slot, which shaved the right and bottom off every icon under 20px.
    protected override Size MeasureOverride(Size availableSize) => new(Math.Min(20, availableSize.Width), Math.Min(20, availableSize.Height));
    protected override void OnRender(DrawingContext dc)
    {
        var size = Math.Min(ActualWidth, ActualHeight);
        if (size <= 0 || !Shapes.TryGetValue(Kind, out var shape)) return;
        dc.PushTransform(new TranslateTransform((ActualWidth - size) / 2, (ActualHeight - size) / 2));
        dc.PushTransform(new ScaleTransform(size / 24, size / 24));
        if (shape.Tint is not null)
        {
            dc.PushOpacity(TintOpacity);
            dc.DrawGeometry(Foreground, null, shape.Tint);
            dc.Pop();
        }
        if (shape.Filled)
            dc.DrawGeometry(Foreground, null, shape.Line);
        else
            dc.DrawGeometry(null, new Pen(Foreground, Stroke) { StartLineCap = PenLineCap.Round, EndLineCap = PenLineCap.Round, LineJoin = PenLineJoin.Round }, shape.Line);
        dc.Pop(); dc.Pop();
    }
}
