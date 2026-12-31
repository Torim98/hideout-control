using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using BepInEx.Configuration;
using BepInEx.Unity.IL2CPP;
using BepInEx.Unity.IL2CPP.Configuration;
using EFT;
using EFT.UI.Screens;
using Fika.Core.Main.Utils;
using Hideout.Shared;
using UnityEngine;

namespace Hideout.ClientMod;

/// <summary>
/// Tastenübersicht. Im Menü und im Inventar öffnet und schließt ein Tastendruck sie, im Raid ist sie nur zu sehen, solange man die Taste hält.
/// Gezeichnet wird mit denselben Mitteln wie das F12-Menü, andere sind im Spiel zum Teil entfernt.
/// </summary>
public class KeyHelp : MonoBehaviour
{
    private static ConfigEntry<KeyboardShortcut> _key;
    private static ConfigEntry<bool> _hint;

    private readonly struct Row(string left, string right, bool header, bool warn) { public readonly string Left = left, Right = right; public readonly bool Header = header, Warn = warn; }

    private bool _open, _held, _broken, _menu;
    private float _check;
    private List<Row> _rows = [];
    private Texture2D _back;
    private GUIStyle _head, _keys, _text, _warn;
    private int _styledFor;

    public KeyHelp(IntPtr pointer) : base(pointer) { }

    public static void Setup(BasePlugin plugin)
    {
        _key = plugin.Config.Bind(KeyOverview.OwnSection, KeyOverview.OwnKey, new KeyboardShortcut(KeyCode.F1), "Zeigt alle wichtigen Tasten. Im Raid nur, solange die Taste gehalten wird.");
        _hint = plugin.Config.Bind(KeyOverview.OwnSection, "Hint", true, "Im Hauptmenü klein auf die Tastenübersicht hinweisen.");
        plugin.AddComponent<KeyHelp>();
    }

    private void Update()
    {
        if (_broken || FikaBackendUtils.IsHeadless) return;
        try
        {
            // Bewusst nicht IsDown(): Das verlangt, dass sonst nichts gedrückt ist, beim Laufen im Raid ginge es also nicht
            var shortcut = _key.Value;
            var pressed = shortcut.MainKey != KeyCode.None && Input.GetKey(shortcut.MainKey) && shortcut.Modifiers.All(Input.GetKey);
            var (down, raid) = (pressed && !_held, InGameStatus.InRaid);
            _held = pressed;
            if (raid && !On(EEftScreenType.Inventory))
            {
                if (down) Load(true);
                _open = pressed;
                _menu = false;
                return;
            }
            if (down && !(_open = !_open)) return;
            if (down) Load(false);
            // Der Hinweis braucht keine Prüfung in jedem Bild
            if ((_check -= Time.deltaTime) > 0) return;
            _check = 0.5f;
            _menu = !raid && _hint.Value && On(EEftScreenType.MainMenu);
        }
        catch (Exception ex) { Stop(ex); }
    }

    private static bool On(EEftScreenType screen) => EftScreenManager.Instance is { } manager && manager.CheckCurrentScreen(screen);

    private void Load(bool raid)
    {
        var plugins = IL2CPPChainloader.Instance.Plugins;
        var ini = Path.Combine(BepInEx.Paths.GameRootPath, "SPT_Runtime", "user", "sptSettings", "Control.ini");
        var lines = KeyOverview.Read(BepInEx.Paths.ConfigPath, ini, guid => plugins.ContainsKey(guid));
        _rows = [];
        foreach (var group in lines.Where(line => !raid || line.Place is KeyPlace.Everywhere or KeyPlace.Raid).GroupBy(line => line.Place))
        {
            _rows.Add(new Row(KeyOverview.Title(group.Key), "", true, false));
            foreach (var line in group) _rows.Add(new Row(line.Keys, line.Known ? line.Action : $"{line.Action} ({line.Source})", false, line.Clash is not null));
        }
        if (_rows.Any(row => row.Warn)) _rows.Add(new Row("Gelb", "Taste ist doppelt belegt", false, true));
    }

    private void OnGUI()
    {
        if (_broken || !_open && !_menu || Event.current.type != EventType.Repaint) return;
        try { Draw(); }
        catch (Exception ex) { Stop(ex); }
    }

    private void Draw()
    {
        var scale = Mathf.Max(0.7f, Screen.height / 1080f);
        Prepare(scale);
        if (!_open)
        {
            var hint = new Rect(Screen.width - 210 * scale, Screen.height - 96 * scale, 190 * scale, 30 * scale);
            Fill(hint);
            Write(hint, $"{KeyOverview.Show(Keys())} – Tasten", _head, 12 * scale);
            return;
        }

        float line = 25 * scale, column = 560 * scale, pad = 24 * scale;
        var columns = Mathf.Clamp(Mathf.CeilToInt(_rows.Count * line / (Screen.height * 0.8f)), 1, Mathf.Max(1, Mathf.FloorToInt((Screen.width - 2 * pad) / column)));
        var perColumn = Mathf.CeilToInt(_rows.Count / (float)columns);
        float width = columns * column + 2 * pad, height = perColumn * line + 2 * pad;
        var window = new Rect((Screen.width - width) / 2, Mathf.Max(0, (Screen.height - height) / 2), width, height);
        Fill(window);
        for (var i = 0; i < _rows.Count; i++)
        {
            var row = _rows[i];
            var at = new Rect(window.x + pad + i / perColumn * column, window.y + pad + i % perColumn * line, column - pad, line);
            if (row.Header) { Write(at, row.Left, _head, 0); continue; }
            Write(new Rect(at.x, at.y, 170 * scale, line), row.Left, row.Warn ? _warn : _keys, 0);
            Write(new Rect(at.x + 175 * scale, at.y, at.width - 175 * scale, line), row.Right, _text, 0);
        }
    }

    private static string[] Keys() => [_key.Value.MainKey.ToString(), .. _key.Value.Modifiers.Select(key => key.ToString())];

    private void Prepare(float scale)
    {
        if (_back == null)
        {
            _back = new Texture2D(1, 1, TextureFormat.RGBA32, false);
            _back.SetPixels32(new[] { new Color32(12, 12, 11, 235) });
            _back.Apply();
            // Sonst räumt Unity das Bild beim Wechsel der Karte weg
            _back.hideFlags = HideFlags.HideAndDontSave;
        }
        var size = Mathf.RoundToInt(16 * scale);
        if (_head != null && _styledFor == size) return;
        _styledFor = size;
        _head = Style(new Color(0.82f, 0.64f, 0.30f), FontStyle.Bold);
        _keys = Style(new Color(0.92f, 0.91f, 0.86f), FontStyle.Bold);
        _text = Style(new Color(0.78f, 0.77f, 0.72f), FontStyle.Normal);
        _warn = Style(new Color(1f, 0.85f, 0.25f), FontStyle.Bold);

        GUIStyle Style(Color color, FontStyle font)
        {
            var style = new GUIStyle();
            style.m_Ptr = GUIStyle.Internal_Copy(style, GUI.skin.label);
            (style.fontSize, style.fontStyle, style.wordWrap, style.alignment) = (size, font, false, TextAnchor.MiddleLeft);
            style.normal.textColor = color;
            return style;
        }
    }

    private void Fill(Rect area) => GUI.DrawTexture(area, _back, ScaleMode.StretchToFill, true);
    private static void Write(Rect area, string text, GUIStyle style, float indent) => style.Draw(new Rect(area.x + indent, area.y, area.width - indent, area.height), new GUIContent(text), -1);

    // Eine .NET-Ausnahme kennt das Spiel nicht, ohne den Hinweis scheitert die Anmeldung der Klasse
    /// <summary>Eine fehlende Funktion im Spiel darf nicht in jedem Bild einen Fehler schreiben.</summary>
    [Il2CppInterop.Runtime.Attributes.HideFromIl2Cpp]
    private void Stop(Exception ex)
    {
        _broken = true;
        Plugin.LogSource.LogError($"Tastenübersicht abgeschaltet: {ex}");
    }
}
