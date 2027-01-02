using System.Collections.Concurrent;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.IO;
using System.Reflection;
using System.Text.RegularExpressions;
using System.Windows.Threading;
using WindPark.Adapters.Session;
using WindPark.Contracts.Common;
using WindPark.Core.Orchestrator;
using WindPark.Core.Presets;
using WindPark.UI.Audio;
using WindPark.UI.Theme;
using WindPark.UI.ViewModels;
using Xunit;

namespace WindPark.UI.Tests;

/// <summary>
/// Structural and runtime guardrails enforcing WindPark's WPF threading, Dispatcher marshaling,
/// CollectionView synchronization, Brush freezing, event-unsubscription symmetry, and UI test
/// isolation contracts across src/ui/ and tests/WindPark.UI.Tests/.
/// </summary>
[Collection("WpfUi")]
public sealed class WpfThreadingAuditTests
{
    private static string LocateRepoRoot()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null)
        {
            if (File.Exists(Path.Combine(dir.FullName, "WindPark.sln")))
            {
                return dir.FullName;
            }
            dir = dir.Parent;
        }
        throw new DirectoryNotFoundException("Could not locate WindPark.sln from test base directory.");
    }

    private static IReadOnlyList<string> EnumerateUiSourceFiles()
    {
        string uiDir = Path.Combine(LocateRepoRoot(), "src", "ui");
        return Directory.EnumerateFiles(uiDir, "*.cs", SearchOption.AllDirectories)
            .Where(p => !p.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)
                     && !p.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase))
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase)
            .ToList();
    }

    private static string StripLineComment(string line)
    {
        int idx = line.IndexOf("//", StringComparison.Ordinal);
        return idx >= 0 ? line[..idx] : line;
    }

    private static string GetPartialGroupKey(string filePath)
    {
        string fileName = Path.GetFileName(filePath);
        if (fileName.EndsWith(".xaml.cs", StringComparison.OrdinalIgnoreCase))
        {
            return fileName[..^".xaml.cs".Length];
        }
        string stem = Path.GetFileNameWithoutExtension(fileName);
        int dotIdx = stem.IndexOf('.');
        return dotIdx > 0 ? stem[..dotIdx] : stem;
    }

    private static SimulationSessionHost CreateSession(string mapId = "texas-high-plains", ulong seed = 73001UL)
    {
        string dataDir = MapPresetLoader.LocateDataDirectory();
        var bundle = MapPresetLoader.LoadMap(dataDir, mapId);
        var world = MapPresetLoader.CreateInitialWorld(bundle);
        var orch = new SimulationOrchestrator(seed, 1, world, [], enforceWallClockWatchdog: false);
        return new SimulationSessionHost(
            mapTitle: bundle.Map.DisplayName,
            orchestrator: orch,
            mapId: bundle.Map.MapId);
    }

    // -------------------------------------------------------------------------
    // 1. Static source audits over src/ui/ and tests/WindPark.UI.Tests/
    // -------------------------------------------------------------------------

    [Fact]
    public void CollectionViewViewModels_NeverCaptureDispatcherBeforeViewCreation()
    {
        var files = EnumerateUiSourceFiles();
        var groups = files.GroupBy(GetPartialGroupKey, StringComparer.OrdinalIgnoreCase);
        var violations = new List<string>();

        var earlyCaptureRegex = new Regex(@"Dispatcher\?\s+_\w+\s*=\s*.*Dispatcher\.FromThread\(", RegexOptions.Compiled);

        foreach (var group in groups)
        {
            bool createsCollectionView = false;
            var earlyHits = new List<string>();

            foreach (var file in group)
            {
                string[] lines = File.ReadAllLines(file);
                for (int i = 0; i < lines.Length; i++)
                {
                    string code = StripLineComment(lines[i]);
                    if (code.Contains("CollectionViewSource.GetDefaultView(", StringComparison.Ordinal)
                        || code.Contains("UiDispatcher.CreateSynchronizedView(", StringComparison.Ordinal))
                    {
                        createsCollectionView = true;
                    }
                    if (earlyCaptureRegex.IsMatch(code))
                    {
                        earlyHits.Add($"{Path.GetFileName(file)}:{i + 1}: {code.Trim()}");
                    }
                }
            }

            if (createsCollectionView && earlyHits.Count > 0)
            {
                violations.AddRange(earlyHits);
            }
        }

        Assert.True(
            violations.Count == 0,
            "Classes creating CollectionViews must capture owner Dispatcher AFTER view initialization via UiDispatcher.CaptureOwner(...):\n"
            + string.Join('\n', violations));
    }

    [Fact]
    public void CollectionViews_AlwaysUseSynchronizedBindingAndCleanup()
    {
        var files = EnumerateUiSourceFiles();
        var directCalls = new List<string>();
        var missingCleanup = new List<string>();

        foreach (var group in files.GroupBy(GetPartialGroupKey, StringComparer.OrdinalIgnoreCase))
        {
            bool usesCreateSync = false;
            bool hasDisableSync = false;

            foreach (var file in group)
            {
                string fileName = Path.GetFileName(file);
                if (string.Equals(fileName, "UiDispatcher.cs", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string[] lines = File.ReadAllLines(file);
                for (int i = 0; i < lines.Length; i++)
                {
                    string code = StripLineComment(lines[i]);
                    if (code.Contains("CollectionViewSource.GetDefaultView(", StringComparison.Ordinal))
                    {
                        directCalls.Add($"{fileName}:{i + 1}: {code.Trim()}");
                    }
                    if (code.Contains("UiDispatcher.CreateSynchronizedView(", StringComparison.Ordinal))
                    {
                        usesCreateSync = true;
                    }
                    if (code.Contains("DisableSynchronization(", StringComparison.Ordinal)
                        || code.Contains("DisableCollectionSynchronization(", StringComparison.Ordinal))
                    {
                        hasDisableSync = true;
                    }
                }
            }

            if (usesCreateSync && !hasDisableSync)
            {
                missingCleanup.Add(group.Key);
            }
        }

        Assert.True(
            directCalls.Count == 0,
            "Use UiDispatcher.CreateSynchronizedView instead of direct CollectionViewSource.GetDefaultView:\n"
            + string.Join('\n', directCalls));
        Assert.True(
            missingCleanup.Count == 0,
            "Classes using UiDispatcher.CreateSynchronizedView must call DisableSynchronization in Dispose/Cleanup:\n"
            + string.Join('\n', missingCleanup));
    }

    [Fact]
    public void DispatcherBeginInvoke_AlwaysGuardsShutdownOrUsesUiDispatcher()
    {
        var files = EnumerateUiSourceFiles();
        var violations = new List<string>();

        foreach (var file in files)
        {
            string fileName = Path.GetFileName(file);
            if (fileName is "UiDispatcher.cs" or "UiSnapshotCoalescer.cs")
            {
                continue;
            }

            string[] lines = File.ReadAllLines(file);
            for (int i = 0; i < lines.Length; i++)
            {
                string code = StripLineComment(lines[i]);
                if (!code.Contains(".BeginInvoke(", StringComparison.Ordinal))
                {
                    continue;
                }

                int start = Math.Max(0, i - 6);
                string window = string.Join('\n', lines[start..(i + 1)].Select(StripLineComment));
                bool hasShutdownGuard = window.Contains("HasShutdownStarted", StringComparison.Ordinal)
                    && window.Contains("HasShutdownFinished", StringComparison.Ordinal);

                if (!hasShutdownGuard)
                {
                    violations.Add($"{fileName}:{i + 1}: {code.Trim()}");
                }
            }
        }

        Assert.True(
            violations.Count == 0,
            "All Dispatcher.BeginInvoke calls must use UiDispatcher.Marshal/Post or guard HasShutdownStarted && HasShutdownFinished:\n"
            + string.Join('\n', violations));
    }

    [Fact]
    public void ApplicationCurrentResources_AlwaysChecksDispatcherAccess()
    {
        var files = EnumerateUiSourceFiles();
        var violations = new List<string>();

        foreach (var file in files)
        {
            string fileName = Path.GetFileName(file);
            string text = File.ReadAllText(file);
            bool touchesAppResources = text.Contains("Application.Current.Resources", StringComparison.Ordinal)
                || text.Contains("Application.Current?.Resources", StringComparison.Ordinal)
                || (text.Contains("Application.Current", StringComparison.Ordinal) && text.Contains("app.Resources", StringComparison.Ordinal));

            if (!touchesAppResources)
            {
                continue;
            }

            bool marshalsOrChecks = text.Contains("UiDispatcher.Marshal(", StringComparison.Ordinal)
                || text.Contains("Dispatcher.CheckAccess()", StringComparison.Ordinal);

            if (!marshalsOrChecks)
            {
                violations.Add(fileName);
            }
        }

        Assert.True(
            violations.Count == 0,
            "Files accessing Application.Current.Resources must marshal via UiDispatcher.Marshal or check Dispatcher.CheckAccess():\n"
            + string.Join('\n', violations));
    }

    [Fact]
    public void ExternalEventSubscriptions_HaveSymmetricUnsubscriptions()
    {
        var files = EnumerateUiSourceFiles();
        var subRegex = new Regex(
            @"(?<event>(?:ScadaThemeManager\.ThemeChanged|PopoutWindowRegistry\.PopoutStateChanged|_audioService\.StateChanged|_?session(?:\.ActionButtons)?\.[A-Za-z0-9_]+))\s*\+=\s*(?<rhs>[^;]+);",
            RegexOptions.Compiled);

        var missingUnsub = new List<string>();
        var lambdaLeaks = new List<string>();

        foreach (var group in files.GroupBy(GetPartialGroupKey, StringComparer.OrdinalIgnoreCase))
        {
            string combined = string.Join(
                "\n",
                group.SelectMany(f => File.ReadAllLines(f).Select(StripLineComment)));

            foreach (Match m in subRegex.Matches(combined))
            {
                string ev = m.Groups["event"].Value.Trim();
                string rhs = m.Groups["rhs"].Value.Trim();

                if (rhs.Contains("=>", StringComparison.Ordinal))
                {
                    lambdaLeaks.Add($"{group.Key}: {ev} += {rhs}");
                    continue;
                }

                // Match either _session.Foo -= or session.Foo -= for the same event member.
                string member = ev.Contains('.') ? ev[(ev.IndexOf('.') + 1)..] : ev;
                bool hasUnsub = Regex.IsMatch(combined, $@"{Regex.Escape(member)}\s*-=", RegexOptions.Compiled);
                if (!hasUnsub)
                {
                    missingUnsub.Add($"{group.Key}: {ev} += {rhs}");
                }
            }
        }

        Assert.True(
            lambdaLeaks.Count == 0,
            "External session/theme/audio events must not subscribe anonymous lambdas (cannot unsubscribe):\n"
            + string.Join('\n', lambdaLeaks));
        Assert.True(
            missingUnsub.Count == 0,
            "External session/theme/audio event subscriptions must have a matching -= unsubscription in the same class:\n"
            + string.Join('\n', missingUnsub));
    }

    [Fact]
    public void ViewModelsAndThemePalettes_AlwaysFreezeSolidColorBrushes()
    {
        string uiDir = Path.Combine(LocateRepoRoot(), "src", "ui");
        var targetFiles = Directory.EnumerateFiles(Path.Combine(uiDir, "ViewModels"), "*.cs")
            .Concat(Directory.EnumerateFiles(Path.Combine(uiDir, "Theme"), "*.cs"))
            .OrderBy(p => p, StringComparer.OrdinalIgnoreCase);

        var violations = new List<string>();
        foreach (var file in targetFiles)
        {
            string[] lines = File.ReadAllLines(file);
            for (int i = 0; i < lines.Length; i++)
            {
                string code = StripLineComment(lines[i]);
                if (!code.Contains("new SolidColorBrush(", StringComparison.Ordinal))
                {
                    continue;
                }

                int end = Math.Min(lines.Length, i + 5);
                string window = string.Join('\n', lines[i..end].Select(StripLineComment));
                if (!window.Contains(".Freeze()", StringComparison.Ordinal))
                {
                    violations.Add($"{Path.GetFileName(file)}:{i + 1}: {code.Trim()}");
                }
            }
        }

        Assert.True(
            violations.Count == 0,
            "Every SolidColorBrush created in ViewModels or Theme palettes must call .Freeze():\n"
            + string.Join('\n', violations));
    }

    [Fact]
    public void UiTestsMutatingGlobalState_DeclareWpfUiCollection()
    {
        string testsDir = Path.Combine(LocateRepoRoot(), "tests", "WindPark.UI.Tests");
        string[] staticMutators =
        [
            "ScadaThemeManager.",
            "WpfTestStaRunner.",
            "new PlantGridDiagramRenderer",
            "new TurbineMimicRenderer",
            "new SwitchyardOneLineRenderer",
            "ScadaAlarmPalette.",
            "Color.FromRgb",
            "RelativeLuminance",
            "DialogSizeMemory",
            "PopoutWindowRegistry.",
            "DebugTag.SetEnabled",
            "ScadaTooltipController.Apply"
        ];

        // Dynamically discover every UI type that subscribes to ScadaThemeManager.ThemeChanged internally
        // so tests constructing those types can never run in parallel with ThemeChangedSubscriberCount assertions.
        var themeSubscriberCtors = new HashSet<string>(StringComparer.Ordinal);
        foreach (string uiFile in EnumerateUiSourceFiles())
        {
            string uiText = File.ReadAllText(uiFile);
            if (!uiText.Contains("ThemeChanged +=", StringComparison.Ordinal))
            {
                continue;
            }
            string typeName = Path.GetFileNameWithoutExtension(uiFile).Split('.')[0];
            if (!string.IsNullOrWhiteSpace(typeName))
            {
                themeSubscriberCtors.Add($"new {typeName}(");
            }
        }
        var mutators = staticMutators.Concat(themeSubscriberCtors).Distinct(StringComparer.Ordinal).ToArray();

        var violations = new List<string>();
        foreach (var file in Directory.EnumerateFiles(testsDir, "*.cs").OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
        {
            string fileName = Path.GetFileName(file);
            if (fileName is "WpfTestStaRunner.cs" or "WpfVisualCaptureHelper.cs" or "WpfThreadingAuditTests.cs")
            {
                continue;
            }

            string text = File.ReadAllText(file);
            bool mutatesGlobal = mutators.Any(m => text.Contains(m, StringComparison.Ordinal));
            if (mutatesGlobal && !text.Contains("[Collection(\"WpfUi\")]", StringComparison.Ordinal))
            {
                violations.Add(fileName);
            }
        }

        Assert.True(
            violations.Count == 0,
            "UI test classes mutating or reading global WPF/theme state must declare [Collection(\"WpfUi\")]:\n"
            + string.Join('\n', violations));
    }

    [Fact]
    public void UiTests_NeverContainEarlyReturnNoOpEnvVarFacts()
    {
        string testsDir = Path.Combine(LocateRepoRoot(), "tests", "WindPark.UI.Tests");
        var earlyNoOpRegex = new Regex(
            @"Environment\.GetEnvironmentVariable\s*\([^)]+\)[^;{]*;\s*if\s*\([^)]*(?:IsNullOrWhiteSpace|IsNullOrEmpty|!=|!string\.Equals)[^)]*\)\s*(?:\{\s*)?return;",
            RegexOptions.Compiled | RegexOptions.Singleline);

        var violations = new List<string>();
        foreach (var file in Directory.EnumerateFiles(testsDir, "*.cs").OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
        {
            string fileName = Path.GetFileName(file);
            if (fileName is "WpfVisualCaptureHelper.cs" or "WpfThreadingAuditTests.cs")
            {
                continue;
            }

            string text = File.ReadAllText(file);
            if (earlyNoOpRegex.IsMatch(text))
            {
                violations.Add(fileName);
            }
        }

        Assert.True(
            violations.Count == 0,
            "UI tests must never silently early-return when an env var is unset (use WpfVisualCaptureHelper.ResolveOptionalCaptureDir() instead):\n"
            + string.Join('\n', violations));
    }

    [Fact]
    public void SynchronizedViewModels_RegisterAndDisableEveryObservableCollection()
    {
        var files = EnumerateUiSourceFiles();
        var groups = files.GroupBy(GetPartialGroupKey, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(g => g.Key, g => g.ToList(), StringComparer.OrdinalIgnoreCase);

        var vmTypes = typeof(ScadaMainViewModel).Assembly.GetTypes()
            .Where(t => t.IsClass && !t.IsAbstract
                        && typeof(ObservableBase).IsAssignableFrom(t)
                        && t.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                            .Any(p => typeof(ICollectionView).IsAssignableFrom(p.PropertyType)))
            .OrderBy(t => t.Name, StringComparer.OrdinalIgnoreCase)
            .ToList();

        Assert.NotEmpty(vmTypes);

        var enableBlockRegex = new Regex(
            @"(?:UiDispatcher\.EnableSynchronization|BindingOperations\.EnableCollectionSynchronization)\s*\((?<body>[^;]+)\);",
            RegexOptions.Compiled | RegexOptions.Singleline);
        var createSyncRegex = new Regex(
            @"UiDispatcher\.CreateSynchronizedView\s*\(\s*(?<col>[A-Za-z0-9_]+)\s*,",
            RegexOptions.Compiled);
        var disableBlockRegex = new Regex(
            @"(?:UiDispatcher\.DisableSynchronization|BindingOperations\.DisableCollectionSynchronization)\s*\((?<body>[^;]+)\);",
            RegexOptions.Compiled | RegexOptions.Singleline);

        var violations = new List<string>();
        foreach (var type in vmTypes)
        {
            if (!groups.TryGetValue(type.Name, out var typeFiles))
            {
                violations.Add($"{type.Name}: could not locate source files.");
                continue;
            }

            string combined = string.Join(
                "\n",
                typeFiles.SelectMany(f => File.ReadAllLines(f).Select(StripLineComment)));

            var enabled = new HashSet<string>(StringComparer.Ordinal);
            foreach (Match m in createSyncRegex.Matches(combined))
            {
                enabled.Add(m.Groups["col"].Value.Trim());
            }
            foreach (Match m in enableBlockRegex.Matches(combined))
            {
                foreach (Match id in Regex.Matches(m.Groups["body"].Value, @"\b[A-Z][A-Za-z0-9_]*\b"))
                {
                    enabled.Add(id.Value);
                }
            }

            var disabled = new HashSet<string>(StringComparer.Ordinal);
            foreach (Match m in disableBlockRegex.Matches(combined))
            {
                foreach (Match id in Regex.Matches(m.Groups["body"].Value, @"\b[A-Z][A-Za-z0-9_]*\b"))
                {
                    disabled.Add(id.Value);
                }
            }

            var obsProps = type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Where(p => p.PropertyType.IsGenericType
                            && p.PropertyType.GetGenericTypeDefinition() == typeof(ObservableCollection<>))
                .Select(p => p.Name)
                .OrderBy(n => n, StringComparer.OrdinalIgnoreCase);

            foreach (string propName in obsProps)
            {
                if (!enabled.Contains(propName))
                {
                    violations.Add($"{type.Name}.{propName}: missing EnableSynchronization/CreateSynchronizedView registration.");
                }
                if (!disabled.Contains(propName))
                {
                    violations.Add($"{type.Name}.{propName}: missing DisableSynchronization teardown.");
                }
            }
        }

        Assert.True(
            violations.Count == 0,
            "Every ObservableCollection<T> on a CollectionView-owning ViewModel must be symmetrically enabled and disabled:\n"
            + string.Join('\n', violations));
    }

    [Fact]
    public void UiTests_AlwaysDisposeStatefulViewModels()
    {
        string testsDir = Path.Combine(LocateRepoRoot(), "tests", "WindPark.UI.Tests");
        var declRegex = new Regex(
            @"^(?<indent>\s*)(?<using>using\s+)?(?:var\s+)?(?<name>[A-Za-z_][A-Za-z0-9_]*)\s*=\s*new\s+(?<type>ScadaMainViewModel|TurbineDetailViewModel|DebugControlsViewModel|OtControllersViewModel|MapSelectorViewModel)\(",
            RegexOptions.Compiled);

        var violations = new List<string>();
        foreach (var file in Directory.EnumerateFiles(testsDir, "*.cs").OrderBy(p => p, StringComparer.OrdinalIgnoreCase))
        {
            string fileName = Path.GetFileName(file);
            if (fileName is "WpfThreadingAuditTests.cs")
            {
                continue;
            }

            string[] lines = File.ReadAllLines(file);
            for (int i = 0; i < lines.Length; i++)
            {
                string code = StripLineComment(lines[i]);
                var m = declRegex.Match(code);
                if (!m.Success)
                {
                    continue;
                }
                if (m.Groups["using"].Success)
                {
                    continue;
                }

                string varName = m.Groups["name"].Value;
                // Find the end of the enclosing test method (next [Fact]/[Theory] or EOF).
                int end = lines.Length;
                for (int j = i + 1; j < lines.Length; j++)
                {
                    if (Regex.IsMatch(lines[j], @"^\s*\[(Fact|Theory)\b"))
                    {
                        end = j;
                        break;
                    }
                }

                string methodTail = string.Join('\n', lines[i..end].Select(StripLineComment));
                bool disposed = Regex.IsMatch(
                    methodTail,
                    $@"\b{Regex.Escape(varName)}\??\.(?:Dispose|Cleanup|DetachAudioHandlers)\s*\(",
                    RegexOptions.Compiled);

                if (!disposed)
                {
                    violations.Add($"{fileName}:{i + 1}: '{varName}' ({m.Groups["type"].Value}) must use 'using var' or call Dispose/Cleanup.");
                }
            }
        }

        Assert.True(
            violations.Count == 0,
            "Stateful ViewModels in WindPark.UI.Tests must be disposed to avoid leaking static/session event subscriptions:\n"
            + string.Join('\n', violations));
    }

    // -------------------------------------------------------------------------
    // 2. Deterministic cross-thread runtime stress tests
    // -------------------------------------------------------------------------

    [Fact]
    public void ScadaMainViewModel_CrossThreadThemeAudioAndNameEvents_NeverThrowAndZeroLeak()
    {
        WpfTestStaRunner.RunWithLock(() =>
        {
            var priorTheme = ScadaThemeManager.CurrentMode;
            var exceptions = new ConcurrentQueue<Exception>();
            int postDisposeChanges = 0;

            try
            {
                var owner = new Thread(() =>
                {
                    SimulationSessionHost? session = null;
                    ScadaMainViewModel? vm = null;
                    try
                    {
                        Assert.Null(Dispatcher.FromThread(Thread.CurrentThread));
                        session = CreateSession(seed: 73011UL);
                        vm = new ScadaMainViewModel(session, debugModeEnabled: false);

                        Assert.NotNull(Dispatcher.FromThread(Thread.CurrentThread));
                        Assert.True(ScadaThemeManager.ThemeChangedSubscriberCount >= 1);

                        var tasks = new[]
                        {
                            Task.Run(() =>
                            {
                                try
                                {
                                    for (int i = 0; i < 12; i++)
                                    {
                                        ScadaThemeManager.ApplyTheme(i % 2 == 0 ? UiThemeMode.WinCcLight : UiThemeMode.GraphiteDark, forceBroadcast: true);
                                    }
                                }
                                catch (Exception ex) { exceptions.Enqueue(ex); }
                            }),
                            Task.Run(() =>
                            {
                                try
                                {
                                    for (int i = 0; i < 15; i++)
                                    {
                                        session.SetCustomPlantName($"Stress Plant {i}");
                                        vm.ApplySnapshot(session.CurrentSnapshot);
                                    }
                                }
                                catch (Exception ex) { exceptions.Enqueue(ex); }
                            }),
                            Task.Run(() =>
                            {
                                try
                                {
                                    for (int i = 0; i < 15; i++)
                                    {
                                        vm.SensorsFilterText = i % 2 == 0 ? "TEMP" : string.Empty;
                                        vm.WorkOrdersFilterText = i % 2 == 0 ? "WO" : string.Empty;
                                        vm.InspectionsFilterText = i % 2 == 0 ? "OIL" : string.Empty;
                                    }
                                }
                                catch (Exception ex) { exceptions.Enqueue(ex); }
                            })
                        };
                        Task.WaitAll(tasks);

                        // Verify Dispose unsubscribes cleanly from static ThemeChanged and session events.
                        vm.Dispose();
                        vm.PropertyChanged += (_, _) => Interlocked.Increment(ref postDisposeChanges);
                        ScadaThemeManager.ApplyTheme(UiThemeMode.WinCcLight, forceBroadcast: true);
                        ScadaThemeManager.ApplyTheme(UiThemeMode.GraphiteDark, forceBroadcast: true);
                        session.SetCustomPlantName("After Dispose Plant");
                    }
                    catch (Exception ex)
                    {
                        exceptions.Enqueue(ex);
                    }
                    finally
                    {
                        vm?.Dispose();
                        if (session is not null)
                        {
                            session.DisposeAsync().AsTask().GetAwaiter().GetResult();
                        }
                        Dispatcher.FromThread(Thread.CurrentThread)?.InvokeShutdown();
                    }
                });
                owner.Start();
                owner.Join();
            }
            finally
            {
                ScadaThemeManager.ApplyTheme(priorTheme);
            }

            Assert.Empty(exceptions);
            Assert.Equal(0, postDisposeChanges);
        });
    }

    [Fact]
    public void TurbineDetailViewModel_CrossThreadSnapshotAndEvents_AllCollectionsSafe()
    {
        var exceptions = new ConcurrentQueue<Exception>();

        var owner = new Thread(() =>
        {
            SimulationSessionHost? session = null;
            TurbineDetailViewModel? vm = null;
            try
            {
                Assert.Null(Dispatcher.FromThread(Thread.CurrentThread));
                session = CreateSession(seed: 73012UL);
                string tid = session.CurrentSnapshot.TurbineFleet.Turbines[0].TurbineId;
                vm = new TurbineDetailViewModel(session, tid);
                string sensorId = WindPark.Contracts.Domains.TurbineSensorIds.For(tid).NacAnem;

                Assert.NotNull(Dispatcher.FromThread(Thread.CurrentThread));

                var tasks = new[]
                {
                    Task.Run(() =>
                    {
                        try
                        {
                            for (int i = 0; i < 20; i++)
                            {
                                vm.ApplySnapshot(session.CurrentSnapshot);
                            }
                        }
                        catch (Exception ex) { exceptions.Enqueue(ex); }
                    }),
                    Task.Run(() =>
                    {
                        try
                        {
                            for (int i = 0; i < 12; i++)
                            {
                                vm.CustomNameDraft = $"Unit-{i}";
                                vm.SaveRenameCommand.Execute(null);
                                vm.ToggleWatchSensorCommand.Execute(sensorId);
                                vm.UnitWoFilterText = i % 2 == 0 ? "WO" : string.Empty;
                                vm.UnitInspFilterText = i % 2 == 0 ? "INSP" : string.Empty;
                            }
                        }
                        catch (Exception ex) { exceptions.Enqueue(ex); }
                    }),
                    Task.Run(() =>
                    {
                        try
                        {
                            for (int i = 0; i < 10; i++)
                            {
                                session.ActionButtons.Reset();
                                session.AddCustomInspectionTracker(
                                    tid,
                                    $"CrossThread-{i}",
                                    WindPark.Contracts.Runtime.InspectionTrackerType.MAINTENANCE,
                                    30,
                                    null,
                                    null,
                                    null);
                            }
                        }
                        catch (Exception ex) { exceptions.Enqueue(ex); }
                    })
                };
                Task.WaitAll(tasks);
            }
            catch (Exception ex)
            {
                exceptions.Enqueue(ex);
            }
            finally
            {
                vm?.Dispose();
                if (session is not null)
                {
                    session.DisposeAsync().AsTask().GetAwaiter().GetResult();
                }
                Dispatcher.FromThread(Thread.CurrentThread)?.InvokeShutdown();
            }
        });
        owner.Start();
        owner.Join();

        Assert.Empty(exceptions);
    }

    [Fact]
    public void DebugControlsViewModel_CrossThreadSnapshotAndJumpTime_NeverThrows()
    {
        var exceptions = new ConcurrentQueue<Exception>();

        var owner = new Thread(() =>
        {
            SimulationSessionHost? session = null;
            ScadaMainViewModel? main = null;
            DebugControlsViewModel? dbg = null;
            try
            {
                session = CreateSession(seed: 73013UL);
                main = new ScadaMainViewModel(session, debugModeEnabled: true);
                dbg = new DebugControlsViewModel(session, main);

                Task.Run(() =>
                {
                    try
                    {
                        // Execute jump-time without a WPF SynchronizationContext.
                        dbg.JumpTimeCommand.Execute("5");
                        for (int i = 0; i < 10; i++)
                        {
                            session.SetPaused(i % 2 == 0);
                        }
                        // Allow background task continuation to settle briefly before cleanup.
                        Thread.Sleep(150);
                    }
                    catch (Exception ex) { exceptions.Enqueue(ex); }
                }).GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                exceptions.Enqueue(ex);
            }
            finally
            {
                dbg?.Dispose();
                main?.Dispose();
                if (session is not null)
                {
                    session.DisposeAsync().AsTask().GetAwaiter().GetResult();
                }
                Dispatcher.FromThread(Thread.CurrentThread)?.InvokeShutdown();
            }
        });
        owner.Start();
        owner.Join();

        Assert.Empty(exceptions);
    }

    [Fact]
    public void OtControllersAndMapSelector_CrossThreadRefresh_NeverThrows()
    {
        var exceptions = new ConcurrentQueue<Exception>();

        var owner = new Thread(() =>
        {
            SimulationSessionHost? session = null;
            OtControllersViewModel? otVm = null;
            MapSelectorViewModel? mapVm = null;
            try
            {
                Assert.Null(Dispatcher.FromThread(Thread.CurrentThread));
                session = CreateSession(seed: 73014UL);
                otVm = new OtControllersViewModel(session);
                mapVm = new MapSelectorViewModel();

                Assert.NotNull(Dispatcher.FromThread(Thread.CurrentThread));

                Task.Run(() =>
                {
                    try
                    {
                        for (int i = 0; i < 10; i++)
                        {
                            otVm.RefreshFromSnapshot(session.CurrentSnapshot);
                            otVm.SearchText = i % 2 == 0 ? "PLC" : string.Empty;
                            otVm.AbnormalOnly = i % 2 == 0;
                            mapVm.SearchText = i % 2 == 0 ? "Texas" : string.Empty;
                            mapVm.AccessFilter = i % 2 == 0 ? "ONSHORE" : "ALL";
                            mapVm.RefreshTheme();
                        }
                    }
                    catch (Exception ex) { exceptions.Enqueue(ex); }
                }).GetAwaiter().GetResult();
            }
            catch (Exception ex)
            {
                exceptions.Enqueue(ex);
            }
            finally
            {
                otVm?.Dispose();
                mapVm?.Dispose();
                if (session is not null)
                {
                    session.DisposeAsync().AsTask().GetAwaiter().GetResult();
                }
                Dispatcher.FromThread(Thread.CurrentThread)?.InvokeShutdown();
            }
        });
        owner.Start();
        owner.Join();

        Assert.Empty(exceptions);
    }

    // -------------------------------------------------------------------------
    // 3. BL-176 WPF Rendering, Lifecycle & Memory-Leak Hygiene Guardrails
    // -------------------------------------------------------------------------

    [Fact]
    public void OnRender_NeverAllocatesUnfrozenFreezablesOrParsesGeometry()
    {
        var files = EnumerateUiSourceFiles();
        var forbidden = new (string Label, Regex Pattern)[]
        {
            ("new SolidColorBrush(...)", new Regex(@"\bnew\s+SolidColorBrush\s*\(", RegexOptions.Compiled)),
            ("new Pen(...)", new Regex(@"\bnew\s+Pen\s*\(", RegexOptions.Compiled)),
            ("new DoubleCollection(...)", new Regex(@"\bnew\s+DoubleCollection\s*\(", RegexOptions.Compiled)),
            ("Geometry.Parse(...)", new Regex(@"\bGeometry\.Parse\s*\(", RegexOptions.Compiled))
        };

        var violations = new List<string>();
        foreach (string file in files)
        {
            string[] lines = File.ReadAllLines(file);
            for (int i = 0; i < lines.Length; i++)
            {
                string header = StripLineComment(lines[i]);
                if (!header.Contains("override void OnRender(", StringComparison.Ordinal))
                {
                    continue;
                }

                int braceDepth = 0;
                bool started = false;
                for (int j = i; j < lines.Length; j++)
                {
                    string code = StripLineComment(lines[j]);
                    foreach (char ch in code)
                    {
                        if (ch == '{') { braceDepth++; started = true; }
                        else if (ch == '}') { braceDepth--; }
                    }

                    if (started)
                    {
                        foreach (var (label, pat) in forbidden)
                        {
                            if (pat.IsMatch(code))
                            {
                                violations.Add($"{Path.GetFileName(file)}:{j + 1} [{label}]: {code.Trim()}");
                            }
                        }
                    }

                    if (started && braceDepth <= 0)
                    {
                        break;
                    }
                }
            }
        }

        Assert.True(
            violations.Count == 0,
            "OnRender hot paths must pre-cache and Freeze() brushes, pens, dash arrays, and geometries outside OnRender:\n"
            + string.Join('\n', violations));
    }

    [Fact]
    public void ControlsSubscribingToThemeChangedOnLoaded_GuardAgainstDuplicateTabSwitchSubscriptions()
    {
        var files = EnumerateUiSourceFiles();
        var windowClassRegex = new Regex(@"\bclass\s+\w+\s*:\s*Window\b", RegexOptions.Compiled);
        var violations = new List<string>();

        foreach (var group in files.GroupBy(GetPartialGroupKey, StringComparer.OrdinalIgnoreCase))
        {
            string combined = string.Join('\n', group.Select(File.ReadAllText));
            if (windowClassRegex.IsMatch(combined))
            {
                continue;
            }
            if (combined.Contains("Loaded +=", StringComparison.Ordinal)
                && combined.Contains("ThemeChanged +=", StringComparison.Ordinal))
            {
                bool hasGuard = combined.Contains("_themeSubscribed", StringComparison.Ordinal)
                    || combined.Contains("_isSubscribed", StringComparison.Ordinal)
                    || combined.Contains("_subscribed", StringComparison.Ordinal);
                if (!hasGuard)
                {
                    violations.Add(group.Key);
                }
            }
        }

        Assert.True(
            violations.Count == 0,
            "Controls attaching ScadaThemeManager.ThemeChanged in Loaded must guard duplicate subscriptions with _themeSubscribed:\n"
            + string.Join('\n', violations));
    }

    [Fact]
    public void ApplicationAndWindows_NeverUseAsyncVoidOnExit()
    {
        string root = LocateRepoRoot();
        var appAndUiFiles = EnumerateUiSourceFiles()
            .Concat(Directory.EnumerateFiles(Path.Combine(root, "src", "app"), "*.cs", SearchOption.AllDirectories)
                .Where(p => !p.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)))
            .ToList();

        var asyncVoidOnExit = new Regex(@"\basync\s+override\s+void\s+OnExit\b", RegexOptions.Compiled);
        var violations = new List<string>();
        foreach (string file in appAndUiFiles)
        {
            string[] lines = File.ReadAllLines(file);
            for (int i = 0; i < lines.Length; i++)
            {
                string code = StripLineComment(lines[i]);
                if (asyncVoidOnExit.IsMatch(code))
                {
                    violations.Add($"{Path.GetFileName(file)}:{i + 1}: {code.Trim()}");
                }
            }
        }

        Assert.Empty(violations);
    }

    [Fact]
    public void OperationalChildWindowsWithViewModelDataContext_ClearDataContextOnClose()
    {
        string uiDir = Path.Combine(LocateRepoRoot(), "src", "ui");
        var excludedStems = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "MainWindow",
            "GameMenuWindow",
            "SettingsWindow",
            "AddLogNoteWindow",
            "ControlRoomHelpWindow",
            "AlarmStickyNoteWindow"
        };

        var missing = new List<string>();
        var windowGroups = Directory.EnumerateFiles(uiDir, "*Window*.cs", SearchOption.TopDirectoryOnly)
            .GroupBy(GetPartialGroupKey, StringComparer.OrdinalIgnoreCase)
            .OrderBy(static g => g.Key, StringComparer.OrdinalIgnoreCase);

        foreach (var group in windowGroups)
        {
            if (excludedStems.Contains(group.Key))
            {
                continue;
            }

            string combined = string.Join('\n', group.SelectMany(f => File.ReadAllLines(f).Select(StripLineComment)));
            if (combined.Contains("DataContext =", StringComparison.Ordinal)
                && !combined.Contains("DataContext = null;", StringComparison.Ordinal))
            {
                missing.Add(group.Key);
            }
        }

        Assert.True(
            missing.Count == 0,
            "Operational child windows binding a ViewModel DataContext must set DataContext = null on Closed to break WPF PropertyChangedEventManager retention:\n"
            + string.Join('\n', missing));
    }

    [Fact]
    public void PlayerFacingUiViewsAndViewModels_NeverExposeRawOverallHealthPctStrings()
    {
        string uiDir = Path.Combine(LocateRepoRoot(), "src", "ui");
        var uiFiles = Directory.EnumerateFiles(uiDir, "*.*", SearchOption.AllDirectories)
            .Where(p => (p.EndsWith(".cs", StringComparison.OrdinalIgnoreCase) || p.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase))
                        && !p.Contains($"{Path.DirectorySeparatorChar}obj{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)
                        && !p.Contains($"{Path.DirectorySeparatorChar}bin{Path.DirectorySeparatorChar}", StringComparison.OrdinalIgnoreCase)
                        && !Path.GetFileName(p).StartsWith("Debug", StringComparison.OrdinalIgnoreCase))
            .OrderBy(static p => p, StringComparer.OrdinalIgnoreCase);

        var formattedHealthRegex = new Regex(
            @"\{[^}]*\bOverallHealthPct\b[^}]*\}|\bOverallHealthPct\s*\.\s*ToString\s*\(",
            RegexOptions.Compiled);

        var violations = new List<string>();
        foreach (string file in uiFiles)
        {
            bool isXaml = file.EndsWith(".xaml", StringComparison.OrdinalIgnoreCase);
            string[] lines = File.ReadAllLines(file);
            for (int i = 0; i < lines.Length; i++)
            {
                string raw = lines[i];
                if (!raw.Contains("OverallHealthPct", StringComparison.Ordinal))
                {
                    continue;
                }

                if (isXaml)
                {
                    violations.Add($"{Path.GetFileName(file)}:{i + 1} [XAML binding]: {raw.Trim()}");
                }
                else
                {
                    string code = StripLineComment(raw);
                    if (formattedHealthRegex.IsMatch(code))
                    {
                        violations.Add($"{Path.GetFileName(file)}:{i + 1} [string format]: {code.Trim()}");
                    }
                }
            }
        }

        Assert.True(
            violations.Count == 0,
            "Player-facing UI views and ViewModels must present qualitative condition bands rather than raw OverallHealthPct percentages:\n"
            + string.Join('\n', violations));
    }

    [Fact]
    public void TurbineDetailViewModel_NeverReintroducesDeadUnboundLegacyCollections()
    {
        string[] bannedLegacyCollections =
        [
            "Components",
            "TurbineSensors",
            "UnitOpenWorkOrders",
            "UnitMaintenanceLedger",
            "AvailableRetrofits",
            "FactoryOemPills"
        ];

        var props = typeof(TurbineDetailViewModel)
            .GetProperties(BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic)
            .Select(static p => p.Name)
            .ToHashSet(StringComparer.Ordinal);

        foreach (string banned in bannedLegacyCollections)
        {
            Assert.DoesNotContain(banned, props);
        }
    }

    [Fact]
    public void BessFleetAndPoliciesViewModels_CrossThreadRefreshAndDispose_UnsubscribeCleanly()
    {
        var exceptions = new ConcurrentQueue<Exception>();

        var owner = new Thread(() =>
        {
            SimulationSessionHost? session = null;
            BessGridControlViewModel? bessVm = null;
            FleetAutomationViewModel? fleetVm = null;
            PlantPoliciesViewModel? policiesVm = null;
            try
            {
                session = CreateSession(seed: 73015UL);
                int baseThemeSubs = ScadaThemeManager.ThemeChangedSubscriberCount;

                bessVm = new BessGridControlViewModel(session);
                fleetVm = new FleetAutomationViewModel(session);
                policiesVm = new PlantPoliciesViewModel(session);

                Task.Run(() =>
                {
                    try
                    {
                        for (int i = 0; i < 8; i++)
                        {
                            session.ActionButtons.Reset();
                        }
                    }
                    catch (Exception ex) { exceptions.Enqueue(ex); }
                }).GetAwaiter().GetResult();

                var snap = session.CurrentSnapshot;
                bessVm.RefreshFromSnapshot(snap);
                fleetVm.ApplySnapshot(snap);
                policiesVm.ApplySnapshot(snap);

                bessVm.Dispose();
                bessVm = null;
                fleetVm.Dispose();
                fleetVm = null;
                policiesVm.Dispose();
                policiesVm = null;

                Assert.Equal(baseThemeSubs, ScadaThemeManager.ThemeChangedSubscriberCount);
            }
            catch (Exception ex)
            {
                exceptions.Enqueue(ex);
            }
            finally
            {
                bessVm?.Dispose();
                fleetVm?.Dispose();
                policiesVm?.Dispose();
                if (session is not null)
                {
                    session.DisposeAsync().AsTask().GetAwaiter().GetResult();
                }
                Dispatcher.FromThread(Thread.CurrentThread)?.InvokeShutdown();
            }
        });
        owner.Start();
        owner.Join();

        Assert.Empty(exceptions);
    }

    [Fact]
    public void SnapshotSubscribers_AlwaysRouteThroughUiSnapshotCoalescer()
    {
        var allowlist = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "DebugControlsViewModel" // Dev-only debug console (not player-facing live console)
        };

        var groups = EnumerateUiSourceFiles()
            .GroupBy(GetPartialGroupKey, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var violations = new List<string>();
        var staleAllowlist = new HashSet<string>(allowlist, StringComparer.OrdinalIgnoreCase);

        foreach (var group in groups)
        {
            bool subscribesSnapshot = false;
            bool usesCoalescer = false;
            foreach (var file in group)
            {
                foreach (var rawLine in File.ReadAllLines(file))
                {
                    string code = StripLineComment(rawLine);
                    if (Regex.IsMatch(code, @"SnapshotUpdated\s*\+="))
                    {
                        subscribesSnapshot = true;
                    }
                    if (code.Contains("UiSnapshotCoalescer", StringComparison.Ordinal))
                    {
                        usesCoalescer = true;
                    }
                }
            }

            if (!subscribesSnapshot) continue;

            if (allowlist.Contains(group.Key))
            {
                if (usesCoalescer)
                {
                    violations.Add($"Remove '{group.Key}' from SnapshotSubscribers_AlwaysRouteThroughUiSnapshotCoalescer allowlist — it now uses UiSnapshotCoalescer!");
                }
                else
                {
                    staleAllowlist.Remove(group.Key);
                }
                continue;
            }

            if (!usesCoalescer)
            {
                violations.Add($"{group.Key}: subscribes to SnapshotUpdated without UiSnapshotCoalescer. Mirror AlertsManagementWindow.xaml.cs or ReportsDetailViewModel.cs.");
            }
        }

        foreach (var stale in staleAllowlist)
        {
            violations.Add($"Remove stale entry '{stale}' from SnapshotSubscribers_AlwaysRouteThroughUiSnapshotCoalescer allowlist.");
        }

        Assert.True(violations.Count == 0, string.Join(Environment.NewLine, violations));
    }

    [Fact]
    public void LiveViewModels_NeverClearBoundObservableCollectionsInRefreshPaths()
    {
        var staticModalAllowlist = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "DebugControlsViewModel",
            "DispatchOrderViewModel",
            "GameMenuViewModel",
            "MapSelectorViewModel",
            "NewProjectTicketContext",
            "NewProjectWalkthroughViewModel"
        };

        string vmDir = Path.Combine(LocateRepoRoot(), "src", "ui", "ViewModels");
        var groups = Directory.EnumerateFiles(vmDir, "*.cs", SearchOption.TopDirectoryOnly)
            .GroupBy(GetPartialGroupKey, StringComparer.OrdinalIgnoreCase)
            .ToList();

        var obsPropRegex = new Regex(@"public\s+ObservableCollection<[^>]+>\s+(\w+)\s*\{", RegexOptions.Compiled);
        var methodStartRegex = new Regex(@"\b(?:private|internal|public|protected)\s+(?:static\s+)?[\w<>,\?\(\)\[\]\s]+\s+(ApplySnapshot\w*|Refresh\w*)\s*\(", RegexOptions.Compiled);
        var clearCallRegex = new Regex(@"\b(\w+)\.Clear\(\)", RegexOptions.Compiled);

        var violations = new List<string>();

        foreach (var group in groups)
        {
            if (staticModalAllowlist.Contains(group.Key)) continue;

            var boundCollections = new HashSet<string>(StringComparer.Ordinal);
            foreach (var file in group)
            {
                foreach (var rawLine in File.ReadAllLines(file))
                {
                    var m = obsPropRegex.Match(StripLineComment(rawLine));
                    if (m.Success)
                    {
                        boundCollections.Add(m.Groups[1].Value);
                    }
                }
            }

            if (boundCollections.Count == 0) continue;

            foreach (var file in group)
            {
                string[] lines = File.ReadAllLines(file);
                string? activeMethod = null;
                int methodBraceDepth = 0;
                int braceDepth = 0;

                for (int i = 0; i < lines.Length; i++)
                {
                    string code = StripLineComment(lines[i]);

                    if (activeMethod is null)
                    {
                        var mm = methodStartRegex.Match(code);
                        if (mm.Success && !string.Equals(mm.Groups[1].Value, "RefreshThemeProperties", StringComparison.Ordinal))
                        {
                            activeMethod = mm.Groups[1].Value;
                            methodBraceDepth = braceDepth;
                        }
                    }

                    if (activeMethod is not null)
                    {
                        foreach (Match cm in clearCallRegex.Matches(code))
                        {
                            string target = cm.Groups[1].Value;
                            if (!boundCollections.Contains(target)) continue;

                            bool hasEmptyGuard = false;
                            int checkedNonBlank = 0;
                            for (int back = i - 1; back >= 0 && checkedNonBlank < 4; back--)
                            {
                                string prev = StripLineComment(lines[back]).Trim();
                                if (prev.Length == 0) continue;
                                checkedNonBlank++;
                                if (prev.Contains(".Count == 0", StringComparison.Ordinal)
                                    || prev.Contains("== 0", StringComparison.Ordinal))
                                {
                                    hasEmptyGuard = true;
                                    break;
                                }
                            }

                            if (!hasEmptyGuard)
                            {
                                violations.Add(
                                    $"{Path.GetFileName(file)}:{i + 1} ({activeMethod}): calls {target}.Clear() without empty-source guard. Use ObservableCollectionSync.SyncInPlace/SyncByKey or ScadaMainViewModel.SyncNewestFirstInPlace (mirror ReportsDetailViewModel.cs).");
                            }
                        }
                    }

                    foreach (char ch in code)
                    {
                        if (ch == '{') braceDepth++;
                        else if (ch == '}')
                        {
                            braceDepth--;
                            if (activeMethod is not null && braceDepth <= methodBraceDepth)
                            {
                                activeMethod = null;
                            }
                        }
                    }
                }
            }
        }

        Assert.True(violations.Count == 0, string.Join(Environment.NewLine, violations));
    }

    [Fact]
    public void ThemeChangedControls_DetachOnHostWindowClosed_Bl201()
    {
        var exemptFiles = new HashSet<string>(StringComparer.OrdinalIgnoreCase)
        {
            "ScadaMainViewModel.cs",
            "ReportsDetailViewModel.cs",
            "MainWindow.xaml.cs"
        };

        var violations = new List<string>();
        foreach (string file in EnumerateUiSourceFiles())
        {
            string name = Path.GetFileName(file);
            if (exemptFiles.Contains(name)) continue;

            string text = File.ReadAllText(file);
            if (!text.Contains("ThemeChanged +=", StringComparison.Ordinal)) continue;

            bool isWindow = Regex.IsMatch(text, @"\bclass\s+\w+\s*:\s*Window\b");
            bool detaches = isWindow
                ? text.Contains("Closed +=", StringComparison.Ordinal) && text.Contains("ThemeChanged -=", StringComparison.Ordinal)
                : text.Contains(".Closed += OnHostWindowClosed", StringComparison.Ordinal) && text.Contains("ThemeChanged -=", StringComparison.Ordinal);

            if (!detaches)
            {
                violations.Add(isWindow
                    ? $"{name}: Window subscribes to ThemeChanged without unsubscribing in Closed."
                    : $"{name}: subscribes to ThemeChanged without detaching on host Window.Closed (OnHostWindowClosed).");
            }
        }

        Assert.True(violations.Count == 0, string.Join(Environment.NewLine, violations));
    }

    [Fact]
    public void AlertsManagementWindow_CollectedCleanlyAfterClose_Bl201()
    {
        var session = CreateSession();
        WeakReference<AlertsManagementWindow>? weakWin = null;

        WpfTestStaRunner.Run(() =>
        {
            static WeakReference<AlertsManagementWindow> OpenAndClose(ISimulationSessionHost host)
            {
                var win = new AlertsManagementWindow(host, debugUiEnabled: false);
                win.Show();
                win.UpdateLayout();
                var wr = new WeakReference<AlertsManagementWindow>(win);
                win.Close();
                System.Windows.Input.Keyboard.ClearFocus();
                return wr;
            }

            weakWin = OpenAndClose(session);
            // Pump dispatcher shutdown/deferred callbacks then force two GC passes across finalizer queue.
            Dispatcher.CurrentDispatcher.Invoke(() => { }, DispatcherPriority.ApplicationIdle);
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
        });

        Assert.NotNull(weakWin);
        Assert.False(weakWin!.TryGetTarget(out _), "Expected closed AlertsManagementWindow to be garbage-collected after Close() and finalization.");
    }
}
