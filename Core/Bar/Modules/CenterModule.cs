using System.Diagnostics;
using HyprNetShell.GUI;
using HyprNetShell.Core.Assets;
using HyprNetShell.Core.Bar.Common;
using HyprNetShell.Core.Bar.Dialogs;
using HyprNetShell.Core.Bar.MainDialogTabs;
using HyprNetShell.Core.Bar.Modules.CenterWidgets;
using HyprNetShell.Core.Configuration;
using HyprNetShell.Core.Features.KdeConnect;
using HyprNetShell.Core.Features.OnlineAccounts;
using HyprNetShell.Core.Features.System;
using HyprNetShell.Core.Models;
using HyprNetShell.GUI.Layout;
using HyprNetShell.GUI.Layout.Nodes;
using HyprNetShell.Rendering;
using HyprNetShell.Rendering.Renderers;
using HyprNetShell.Rendering.Primitives;

namespace HyprNetShell.Core.Bar.Modules;

internal sealed class CenterModule : IDrawableModule
{
    private const string CLOCK_IMAGE_RESOURCE_NAME = "HyprNetShell.Assets.Clock_3.png";
    private const string SUN_MOON_IMAGE_RESOURCE_NAME = "HyprNetShell.Assets.Clock_4.png";
    private const int CAROUSEL_PAGE_COUNT = 3;

    public const int WIDTH = CalendarWidget.WIDTH + 12 + WeatherWidget.WIDTH + 12 + ClocksWidget.WIDTH;

    private static readonly EncodedImageData ClockImage = LoadClockImage(CLOCK_IMAGE_RESOURCE_NAME);
    private static readonly EncodedImageData SunMoonImage = LoadClockImage(SUN_MOON_IMAGE_RESOURCE_NAME);

    private readonly NotificationService _notificationService;

    private readonly CalendarWidget _calendar;
    private readonly ClocksWidget _worldClocks;
    private readonly WeatherWidget _weather;
    private readonly DialogService _dialogs;
    private readonly TabsService _tabs;
    private readonly NotificationsWidget _notificationsWidget;
    private readonly TodaysEventsWidget _todaysEvents;
    private readonly ChatGptLimitsWidget _chatGptLimits;
    private readonly KdeConnectService _kdeConnectService;
    private readonly KdeConnectWidget _kdeConnect;
    private readonly ModulesCommon.BoxState _previousPageState = new();
    private readonly ModulesCommon.BoxState _nextPageState = new();

    private float _clockRotation;
    private int _activeCarouselPage;
    private Rect? _clockBounds;

    private readonly NodeWithPopup _node;

    public CenterModule(
        NotificationService notificationService,
        CalendarService calendar,
        ClipboardHistoryService clipboard,
        ChatGptUsageService chatGptUsage,
        KdeConnectService kdeConnect,
        WeatherWidget weather,
        DialogService dialogs,
        TabsService tabs,
        PopupCoordinator popupCoordinator)
    {
        _notificationService = notificationService;

        _node = new(popupCoordinator, "center_module") {
            HorizontalAlignment = ItemsAlignment.Center,
        };
        _calendar = new CalendarWidget(calendar);
        _worldClocks = new ClocksWidget(clipboard);
        _weather = weather;
        _dialogs = dialogs;
        _tabs = tabs;
        _notificationsWidget = new NotificationsWidget(notificationService);
        _todaysEvents = new TodaysEventsWidget(calendar);
        _chatGptLimits = new ChatGptLimitsWidget(chatGptUsage);
        _kdeConnectService = kdeConnect;
        _kdeConnect = new KdeConnectWidget(kdeConnect);
    }

    public Node Draw()
    {
        var now = DateTime.Now;
        var snapshot = _notificationService.Snapshot;
        var fancyClock = AppConfigurationStore.Shared.Snapshot.Visuals?.FancyClock != false;
        if (!fancyClock)
        {
            _clockBounds = null;
        }

        return _node.Draw([
                new BoxNode(400 - 27 - 27)
                {
                    new BoxNode()
                    {
                        Style = new Style()
                        {
                            BorderRadius = 999,
                            ShadowColor = Color.Black with { A = 0.45f },
                            ShadowDistance = 5.0f
                        },
                        OptionalChildren = [
                            BuildDateBadge(now),
                            new BoxNode(148, 36)
                            {
                                Direction = Direction.Horizontal,
                                HorizontalAlignment = ItemsAlignment.Center,
                                VerticalAlignment = ItemsAlignment.Center,
                                OnClick = fancyClock ? null : OpenClocks,
                                Children = fancyClock ? [] : [new TextNode(now.ToString("HH:mm"), 20)],
                                Style = ModulesCommon.ModuleStyle(ThemeManager.Current.Panel, false, false) with
                                {
                                    Padding = new Insets(6, 4),
                                    ShadowColor = null,
                                    Spacing = 6,
                                }
                            },
                            fancyClock ? BuildTimeWidget(now) : null,
                            BuildNotificationsBadge(snapshot),
                        ]
                    }
                }
            ],
            () => BuildPopup(now, snapshot));
        // () => new SpacerNode());
    }

    private BoxNode BuildDateBadge(DateTime now) => new(height: ModulesCommon.STANDARD_WIDGET_HEIGHT) {
        Direction = Direction.Vertical,
        VerticalAlignment = ItemsAlignment.Center,
        Style = ModulesCommon.ModuleStyle(ThemeManager.Current.Panel, right: false) with {
            ShadowColor = null
        },
        Children = [new TextNode(now.ToString(" ddd dd, MMM"), 14)],
    };

    private BoxNode BuildTimeWidget(DateTime now)
    {
        const int CLOCK_SIZE = 160;
        const int SUN_SIZE = 48;
        const int SUN_ORBIT_RADIUS = 67;
        const int OVERLAY_CENTER_X = 80;
        const int OVERLAY_CENTER_Y = -38;
        var targetRotation = ClockTargetRotation(now);
        _clockRotation = PrimitivesMath.LerpSmooth(_clockRotation, targetRotation, 9.0f, Renderer.DeltaTime);
        return new BoxNode(CLOCK_SIZE + 6) {
            Left = (400 - 27 - 27) / 2 - (CLOCK_SIZE + 6) / 2,
            IgnoreLayout = true,
            HorizontalAlignment = ItemsAlignment.Center,
            VerticalAlignment = ItemsAlignment.Center,
            OnClick = OpenClocks,
            Children =
            [
                new BoxNode()
                {
                    IgnoreLayout = true,
                    Top = OVERLAY_CENTER_Y - CLOCK_SIZE / 2,
                    Children =
                    [
                        new BoxNode(new Style
                        {
                            BorderColor = Color.White,
                            BorderWidth = ThemeManager.Current.Border.Width,
                            BorderRadius = 999,
                            BackgroundColor = Color.Black,
                            ShadowColor = Color.Black with { A = 0.45f },
                            ShadowDistance = 5.0f
                        })
                        {
                            new ImageNode(OtherAssets.ClockFace, CLOCK_SIZE, CLOCK_SIZE)
                                { RotationRadians = _clockRotation }
                        }
                    ]
                },
                new BoundsReportingBoxNode(CLOCK_SIZE + 6, CLOCK_SIZE + 6, bounds => _clockBounds = bounds)
                {
                    IgnoreLayout = true,
                    Top = OVERLAY_CENTER_Y - CLOCK_SIZE / 2,
                    Children =
                    [
                        new BoxNode(SUN_SIZE, SUN_SIZE)
                        {
                            HorizontalAlignment = ItemsAlignment.Center,
                            VerticalAlignment = ItemsAlignment.Center,
                            IgnoreLayout = true,
                            Left = (OVERLAY_CENTER_X + 3) - SUN_SIZE / 2 +
                                   (int)(Math.Cos(_clockRotation) * SUN_ORBIT_RADIUS),
                            Top = (OVERLAY_CENTER_X + 3) - SUN_SIZE / 2 +
                                  (int)(Math.Sin(_clockRotation) * SUN_ORBIT_RADIUS),
                            Children =
                            [
                                new ImageNode(OtherAssets.Sun, SUN_SIZE, SUN_SIZE)
                                {
                                    RotationRadians = _clockRotation - (float)Math.PI * 0.5f +
                                                      (float)Math.Sin(GradientOffset()) * 0.15f
                                }
                            ]
                        },

                        new BoxNode(SUN_SIZE, SUN_SIZE)
                        {
                            HorizontalAlignment = ItemsAlignment.Center,
                            VerticalAlignment = ItemsAlignment.Center,
                            IgnoreLayout = true,
                            Left = (OVERLAY_CENTER_X + 3) - SUN_SIZE / 2 +
                                   (int)(Math.Cos(_clockRotation + Math.PI) * SUN_ORBIT_RADIUS),
                            Top = (OVERLAY_CENTER_X + 3) - SUN_SIZE / 2 +
                                  (int)(Math.Sin(_clockRotation + Math.PI) * SUN_ORBIT_RADIUS),
                            Children =
                            [
                                new ImageNode(OtherAssets.Moon, SUN_SIZE, SUN_SIZE)
                                {
                                    RotationRadians = _clockRotation + (float)Math.PI * 0.5f +
                                                      (float)Math.Sin(GradientOffset()) * 0.15f
                                }
                            ]
                        }
                    ]
                },
                new BoxNode
                {
                    Style = new Style { Padding = new Insets(-2, 0, 0, 0) },
                    IgnoreLayout = true,
                    Children =
                    [
                        new TextNode(now.ToString("HH:mm"), 24)
                        {
                            ShadowColor = Color.FromRgb(0, 0, 0, 0.9f),
                            ShadowDistance = 2,
                        },
                    ]
                },
            ],
        };
    }

    private BoxNode BuildNotificationsBadge(NotificationsSnapshot snapshot) => new(height: ModulesCommon.STANDARD_WIDGET_HEIGHT) {
        Direction = Direction.Horizontal,
        VerticalAlignment = ItemsAlignment.Center,
        OnClick = _notificationService.ToggleDoNotDisturb,
        Style = ModulesCommon.ModuleStyle(ThemeManager.Current.Panel, left: false) with {
            ShadowColor = null
        },
        Children =
        [
            ModulesCommon.BuildTextWithIcon(snapshot.DoNotDisturb ? Icons.BellOff : Icons.Bell, $"{snapshot.Count}")
        ],
    };

    private BoxNode BuildPopup(DateTime now, NotificationsSnapshot snapshot)
    {
        if (_kdeConnectService.Snapshot.Devices.Any(static device =>
                device.PairingState == KdeConnectPairingState.IncomingRequest))
        {
            _activeCarouselPage = 2;
        }

        return new BoxNode {
            Direction = Direction.Vertical,
            VerticalAlignment = ItemsAlignment.Start,
            HorizontalAlignment = ItemsAlignment.Stretch,
            Style = ModulesCommon.PopupStyle(),
            Children =
            [
                new BoxNode(new Style { Spacing = 12 }, ItemsAlignment.Stretch, ItemsAlignment.Stretch)
                {
                    BuildPageButton(-1, _previousPageState.UpdateColor(ThemeManager.Current.Panel)),
                    BuildCarouselPage(now),
                    BuildPageButton(1, _nextPageState.UpdateColor(ThemeManager.Current.Panel)),
                },
                BuildCarouselNavigation(),
                ModulesCommon.BuildDivider(ThemeManager.Current.Border, height: 12),
                _notificationsWidget.Draw(snapshot, openNotifications: OpenNotifications),
            ],
        };
    }

    private BoxNode BuildCarouselPage(DateTime now) => new(new Style { Spacing = 12 }) {
        VerticalAlignment = ItemsAlignment.Stretch,
        OnScroll = (x) => ChangeCarouselPage((int)MathF.Max(MathF.Min(MathF.Floor(x), 1), -1)),
        Children = _activeCarouselPage switch {
            0 =>
            [
                _calendar.Draw(now, OpenCalendar, showTooltips: true, handleScroll: false),
                _worldClocks.Draw(now, OpenWorldClocks),
                _weather.Draw(OpenWeather),
            ],
            1 =>
            [
                _todaysEvents.Draw(now, OpenCalendar),
                _chatGptLimits.Draw(),
            ],
            2 => [_kdeConnect.Draw(OpenKdeConnect)],
            _ => Array.Empty<Node>()
        },
    };

    private BoxNode BuildCarouselNavigation() => new(height: 16) {
        HorizontalAlignment = ItemsAlignment.Center,
        VerticalAlignment = ItemsAlignment.Center,
        Style = Style.Spacer,
        Children =
        [
            BuildPageIndicator(0),
            BuildPageIndicator(1),
            BuildPageIndicator(2),
        ],
    };

    private BoxNode BuildPageIndicator(int page) => new(8, 8) {
        OnClick = () => _activeCarouselPage = page,
        Style = new Style {
            BackgroundColor = page == _activeCarouselPage ? ThemeManager.Current.Active : ThemeManager.Current.Text.MutedColor,
            BorderRadius = 999,
        },
    };

    private void ChangeCarouselPage(int direction) =>
        _activeCarouselPage = (_activeCarouselPage + direction + CAROUSEL_PAGE_COUNT) % CAROUSEL_PAGE_COUNT;

    private BoxNode BuildPageButton(int direction, ModulesCommon.BoxState state) => new(28) {
        HorizontalAlignment = ItemsAlignment.Center,
        VerticalAlignment = ItemsAlignment.Center,
        OnClick = () => ChangeCarouselPage(direction),
        IsHovered = state.Hovered,
        Style = ModulesCommon.ModuleStyle(state.Background) with {
            Padding = 0,
            BorderRadius = 8,
            BorderWidth = 0,
        },
        Children = [new ImageNode(direction > 0 ? Icons.ChevronRight : Icons.ChevronLeft, color: ThemeManager.Current.Text)],
    };

    private void OpenNotifications()
    {
        _node.ClosePopup();
        _dialogs.Open<CompositeWindow>([_tabs.Get<NotificationsTab>()]);
    }

    private void OpenCalendar()
    {
        _node.ClosePopup();
        _dialogs.Open<CompositeWindow>([_tabs.Get<CalendarTab>()]);
    }

    private void OpenWeather()
    {
        _node.ClosePopup();
        _dialogs.Open<CompositeWindow>([_tabs.Get<WeatherTab>()]);
    }

    private void OpenWorldClocks()
    {
        _node.ClosePopup();
        _dialogs.Open<CompositeWindow>([_tabs.Get<ClocksTab>()]);
    }

    private void OpenKdeConnect()
    {
        _node.ClosePopup();
        _dialogs.Open<CompositeWindow>([_tabs.Get<KdeConnectTab>()]);
    }

    private static double GradientOffset() => (Environment.TickCount64 % 4600 / 4600.0) * Math.PI * 2;

    private float ClockTargetRotation(DateTime now)
    {
        var target = DayRotation(now);
        if (!_node.IsHovered || _clockBounds is not { } bounds || !Layout.Input.HasPointer)
        {
            return ClosestEquivalentAngle(target, _clockRotation);
        }

        var centerX = bounds.X + bounds.Width * 0.5f;
        var centerY = bounds.Y + bounds.Height * 0.5f;
        var pointerX = Layout.Input.PointerX - centerX;
        var pointerY = Layout.Input.PointerY - centerY;
        var distanceSquared = pointerX * pointerX + pointerY * pointerY;

        if (distanceSquared <= 0.01f)
        {
            return ClosestEquivalentAngle(target, _clockRotation);
        }

        var pointerAngle = MathF.Atan2(pointerY, pointerX);
        var isDaytime = now.Hour is >= 6 and < 18;
        target = isDaytime ? pointerAngle : pointerAngle - MathF.PI;

        return ClosestEquivalentAngle(target, _clockRotation);
    }

    private static float ClosestEquivalentAngle(float angle, float reference) =>
        reference + MathF.IEEERemainder(angle - reference, MathF.Tau);

    private static float DayRotation(DateTime now) =>
        (float)((now.TimeOfDay.TotalDays * Math.Tau) - 0.5 * Math.PI);

    private sealed class BoundsReportingBoxNode(int width, int height, Action<Rect> reportBounds)
        : BoxNode(width, height)
    {
        public override void Draw(IRenderApi renderer, int x, int y)
        {
            reportBounds(new Rect(x, y, Width, Height));
            base.Draw(renderer, x, y);
        }
    }

    private static EncodedImageData LoadClockImage(string path)
    {
        using var stream = typeof(CenterModule).Assembly.GetManifestResourceStream(path)
                           ?? throw new InvalidOperationException($"Embedded clock image '{path}' was not found.");
        using var buffer = new MemoryStream((int)stream.Length);
        stream.CopyTo(buffer);
        return new EncodedImageData("image/png", buffer.ToArray());
    }

    private static void OpenClocks()
    {
        try
        {
            Process.Start(new ProcessStartInfo {
                FileName = "gnome-clocks",
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
            });
        }
        catch
        {
            // The clock application is optional.
        }
    }
}
