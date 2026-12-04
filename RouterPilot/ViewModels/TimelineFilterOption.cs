using CommunityToolkit.Mvvm.ComponentModel;

namespace RouterPilot.ViewModels;

public partial class TimelineFilterOption(string name, bool isOn, bool isAvailable = true) : ObservableObject
{
    public string Name { get; } = name;
    [ObservableProperty] private bool isOn = isOn;
    [ObservableProperty] private bool isAvailable = isAvailable;
}

public partial class TimelineChoiceOption(string name, bool isSelected) : ObservableObject
{
    public string Name { get; } = name;
    [ObservableProperty] private bool isSelected = isSelected;
}
