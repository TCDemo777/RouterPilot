using System.Windows;
using System.Runtime.CompilerServices;

[assembly: InternalsVisibleTo("RouterPilot.NetworkHealthHarness")]
[assembly: InternalsVisibleTo("RouterPilot.VpnMutationHarness")]
[assembly: InternalsVisibleTo("RouterPilot.PassLockHarness")]
[assembly: InternalsVisibleTo("RouterPilot.CpuTelemetryHarness")]

[assembly: ThemeInfo(
    ResourceDictionaryLocation.None,            //where theme specific resource dictionaries are located
                                                //(used if a resource is not found in the page,
                                                // or application resource dictionaries)
    ResourceDictionaryLocation.SourceAssembly   //where the generic resource dictionary is located
                                                //(used if a resource is not found in the page,
                                                // app, or any theme specific resource dictionaries)
)]
