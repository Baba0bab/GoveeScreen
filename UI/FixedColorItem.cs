// SPDX-License-Identifier: GPL-3.0-or-later
// Copyright (C) 2025-2026 Baba0bab — GoveeScreen

using System.ComponentModel;
using System.Windows.Media;
using GoveeScreenV2.Core;

namespace GoveeScreenV2.UI;

/// <summary>
/// Entrée « Couleur fixe » de la liste des écrans : pastille et description mises à jour en
/// direct pendant qu'on règle la couleur, sans reconstruire la liste.
/// </summary>
public sealed class FixedColorItem : INotifyPropertyChanged
{
    public string Name => Loc.T("Display.FixedColor");

    /// <summary>« Éteinte », « #FF7A1A · 80 % », « Blanc 2700 K · 80 % ».</summary>
    public string Detail { get; private set; } = "";

    public Brush Swatch { get; private set; } = Brushes.Transparent;

    /// <summary>Lampe éteinte : la pastille montre un symbole d'alimentation.</summary>
    public bool IsOff { get; private set; }

    public event PropertyChangedEventHandler? PropertyChanged;

    public void Update(FixedColor color, string detail)
    {
        var (r, g, b) = color.DisplayColor;
        var brush = new SolidColorBrush(Color.FromRgb(r, g, b));
        brush.Freeze();
        Detail = detail;
        Swatch = brush;
        IsOff = color.Mode == FixedColorMode.Off;
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(null));   // toutes les propriétés
    }

    /// <summary>Nom lu par UI Automation (élément de liste).</summary>
    public override string ToString() => Name;
}
