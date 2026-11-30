using System.Diagnostics;
using System.Runtime.InteropServices;
using HyprNetShell.Core.Logging;
using HyprNetShell.Core.LockScreen;
using HyprNetShell.Core.Platform;
using HyprNetShell.Rendering;
using HyprNetShell.GUI;
using HyprNetShell.GUI.Layout;
using HyprNetShell.Native.Managed;
using HyprNetShell.Rendering.Renderers;
using System.Runtime.Versioning;

namespace HyprNetShell.Application.Greeter;

internal static partial class GreeterApplication
{
    private const string COMPOSITOR_CONFIG = """
        hl.monitor({
            output = "",
            mode = "preferred",
            position = "auto",
            scale = 1,
        })
        hl.config({
            misc = {
                disable_hyprland_logo = true,
                disable_splash_rendering = true,
                disable_autoreload = true,
            },
            cursor = { invisible = true },
            animations = { enabled = false },
            xwayland = { enabled = false },
        })
        """;

    internal static int Run()
    {
        AppLogger.Initialize();
        try
        {
            var socketPath = Environment.GetEnvironmentVariable("GREETD_SOCK");
            if (string.IsNullOrEmpty(socketPath) || !Path.IsPathFullyQualified(socketPath))
            {
                throw new InvalidOperationException("Run --greeter as greetd's default session with GREETD_SOCK set to an absolute path.");
            }

            using var greetd = GreetdClient.Connect(socketPath);
            using var shutdown = new CancellationTokenSource();
            using var sigterm = PosixSignalRegistration.Create(PosixSignal.SIGTERM, context =>
            {
                context.Cancel = true;
                shutdown.Cancel();
            });
            using var sigint = PosixSignalRegistration.Create(PosixSignal.SIGINT, context =>
            {
                context.Cancel = true;
                shutdown.Cancel();
            });
            return RunCompositor(greetd, shutdown.Token);
        }
        catch (OperationCanceledException)
        {
            return 1;
        }
        catch (Exception exception)
        {
            AppLogger.Error("Greeter", "Greeter failed", exception);
            Console.Error.WriteLine($"HyprNetShell greeter: {exception.Message}");
            return 1;
        }
        finally
        {
            AppLogger.Shutdown();
        }
    }

    private static int RunCompositor(GreetdClient greetd, CancellationToken token)
    {
        // A private runtime directory isolates the Wayland socket and Hyprland instance from other sessions.
        var runtime = Directory.CreateTempSubdirectory("hns-greeter-");
        try
        {
            var config = Path.Combine(runtime.FullName, "greeter.lua");
            File.WriteAllText(config, COMPOSITOR_CONFIG);
            var info = new ProcessStartInfo("start-hyprland") { UseShellExecute = false };
            info.ArgumentList.Add("--");
            info.ArgumentList.Add("--config");
            info.ArgumentList.Add(config);
            foreach (var key in new[] { "WAYLAND_DISPLAY", "WAYLAND_SOCKET", "DISPLAY", "HYPRLAND_INSTANCE_SIGNATURE", "GREETD_SOCK", "DBUS_SESSION_BUS_ADDRESS" })
            {
                info.Environment.Remove(key);
            }

            info.Environment["XDG_RUNTIME_DIR"] = runtime.FullName;
            info.Environment["HYPRLAND_NO_SD_VARS"] = "1";
            using var compositor = Process.Start(info) ?? throw new InvalidOperationException("Could not run start-hyprland for the greeter.");
            try
            {
                var display = WaitForDisplay(compositor, runtime.FullName, token);
                // libwayland reads libc's environment, not the managed environment block.
                if (UnsetEnvironment("WAYLAND_SOCKET") != 0 || SetEnvironment("WAYLAND_DISPLAY", display, 1) != 0)
                {
                    throw new InvalidOperationException("Could not configure the native Wayland connection for the greeter.");
                }

                return RunView(greetd, compositor, token);
            }
            finally
            {
                StopCompositor(compositor, runtime.FullName);
            }
        }
        finally
        {
            runtime.Delete(recursive: true);
        }
    }

    private static string WaitForDisplay(Process compositor, string runtime, CancellationToken token)
    {
        var start = Stopwatch.GetTimestamp();
        while (Stopwatch.GetElapsedTime(start) < TimeSpan.FromSeconds(15))
        {
            token.ThrowIfCancellationRequested();
            if (compositor.HasExited)
            {
                throw new InvalidOperationException($"The greeter compositor exited during startup ({compositor.ExitCode}).");
            }

            var display = Directory.EnumerateFileSystemEntries(runtime, "wayland-*")
                .FirstOrDefault(path => !path.EndsWith(".lock", StringComparison.Ordinal));
            if (display is not null)
            {
                return display;
            }

            Thread.Sleep(50);
        }

        throw new TimeoutException("Hyprland did not create its greeter Wayland socket.");
    }

    private static int RunView(GreetdClient greetd, Process compositor, CancellationToken token)
    {
        using var layer = new HyprLayer(1);
        if (!layer.MakeCurrent(0))
        {
            throw new InvalidOperationException("Could not initialize greeter EGL rendering.");
        }

        using var renderer = new Renderer((int)HyprLayer.TARGET_FRAMERATE, HyprLayer.GetProcAddress);
        var accounts = LoginAccounts.EnumerateAsync(token).GetAwaiter().GetResult();
        if (accounts.Length == 0)
        {
            AppLogger.Warning("Greeter", "No login accounts matched the UID range and shell filters.");
        }

        using var conversation = new GreeterConversation(greetd, accounts, GreeterPreferences.ReadLastAccount(), token);
        var wallpaper = Task.Run(() => GreeterPreferences.LoadWallpaper(token), token);
        var view = new LockScreenView();
        var background = ThemeManager.Current.Panel with { A = 1 };
        ulong? ownerId = null;
        while (!token.IsCancellationRequested && !compositor.HasExited && layer.Update(ownerId, discardOtherText: true))
        {
            var owner = layer.Outputs.FirstOrDefault(output => output.Id == ownerId);
            try
            {
                if (owner is not null)
                {
                    conversation.HandleInput(owner.PressedKey, owner.ControlPressed, layer.SensitiveTextInput);
                }
                else
                {
                    ownerId = layer.Outputs.FirstOrDefault()?.Id;
                    layer.SetKeyboardInteractiveBar(ownerId ?? 0);
                }
            }
            finally
            {
                layer.ClearSensitiveTextInput();
            }

            // Input collected while waiting for PAM belongs to the old prompt, not the new one.
            conversation.Update();
            if (conversation.SessionScheduled)
            {
                GreeterPreferences.RememberAccount(conversation.SelectedAccount!);
                return 0;
            }

            var wallpaperImage = wallpaper.IsCompletedSuccessfully ? wallpaper.Result : null;
            foreach (var output in layer.Outputs)
            {
                if (!layer.MakeCurrent(output.Id))
                {
                    continue;
                }

                renderer.BeginFrame(output.Width, output.Height, background);
                Layout.Input = output.Input;
                Layout.BeginInputRegionFrame(output.Id);
                using (var layout = new Layout(renderer, output.Width, output.Height))
                {
                    var picker = conversation.PickingAccount
                        ? AccountPickerView.Build(accounts, conversation.SelectedIndex, conversation.SelectAccount)
                        : null;
                    layout.AddNode(view.Build(output.Width, output.Height, conversation.SecretLength,
                        conversation.Status, wallpaperImage, conversation.Account, conversation.Prompt, conversation.VisibleInput,
                        fieldPlaceholder: "Response", showField: conversation.ShowField, accountPicker: picker));
                }

                Layout.DrawLayers();
                layer.SetInputRegions(output.Id, Layout.GetInputRegions());
                renderer.EndFrame();
                layer.SwapBuffers(output.Id);
            }

            layer.PaceFrame();
        }

        if (!token.IsCancellationRequested)
        {
            throw new InvalidOperationException("The greeter lost its Wayland compositor before scheduling a session.");
        }

        return 1;
    }

    private static void StopCompositor(Process compositor, string runtime)
    {
        if (compositor.HasExited || (TryRequestCompositorExit(runtime) && compositor.WaitForExit(4000)))
        {
            return;
        }

        AppLogger.Warning("Greeter", "The greeter compositor did not exit cleanly; stopping the start-hyprland process tree.");
        try
        {
            compositor.Kill(entireProcessTree: true);
        }
        catch (InvalidOperationException) when (compositor.HasExited) { }

        if (!compositor.WaitForExit(5000))
        {
            throw new TimeoutException("Could not stop the greeter compositor supervisor.");
        }
    }

    private static bool TryRequestCompositorExit(string runtime)
    {
        var instances = Path.Combine(runtime, "hypr");
        try
        {
            if (!Directory.Exists(instances))
            {
                return false;
            }

            // The private runtime directory prevents hyprctl from addressing another session.
            var instance = Directory.EnumerateDirectories(instances)
                .FirstOrDefault(path => File.Exists(Path.Combine(path, ".socket.sock")));
            if (instance is null)
            {
                return false;
            }

            var info = new ProcessStartInfo("hyprctl") { UseShellExecute = false };
            info.Environment["XDG_RUNTIME_DIR"] = runtime;
            info.ArgumentList.Add("--instance");
            info.ArgumentList.Add(Path.GetFileName(instance));
            info.ArgumentList.Add("dispatch");
            info.ArgumentList.Add("hl.dsp.exit()");
            using var command = Process.Start(info);
            if (command is null)
            {
                return false;
            }

            if (!command.WaitForExit(2000))
            {
                command.Kill();
                return false;
            }

            return command.ExitCode == 0;
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            AppLogger.Warning("Greeter", "Could not dispatch a clean exit to the greeter compositor.", exception);
            return false;
        }
    }

    [LibraryImport("libc", EntryPoint = "setenv", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int SetEnvironment(string name, string value, int overwrite);

    [LibraryImport("libc", EntryPoint = "unsetenv", StringMarshalling = StringMarshalling.Utf8)]
    private static partial int UnsetEnvironment(string name);

}
