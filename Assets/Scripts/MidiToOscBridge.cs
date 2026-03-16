using UnityEngine;
using UnityEngine.InputSystem;
using OscJack;
using System.Collections.Generic;

/// <summary>
/// Aerodrums 2 MIDI → OSC ブリッジ
///
/// Minis経由でMIDI Note Onを受信し、OscJackでOSC送信する。
/// DrumMap は Addictive Drums 2 デフォルトキーマップ準拠 (19パッド)。
/// 送信先IP/PortはUIから変更可能。
///
/// OSCメッセージ仕様 (int note, float velocity):
///   /drum/kick
///   /drum/snare          /drum/snare/sidestick   /drum/snare/rimshot
///   /drum/hihat/closed   /drum/hihat/open        /drum/hihat/foot
///   /drum/tom/1  /drum/tom/2  /drum/tom/3  /drum/tom/4  /drum/tom/5
///   /drum/crash/1        /drum/crash/2
///   /drum/splash         /drum/china
///   /drum/ride/tip       /drum/ride/bell         /drum/ride/edge
///   /drum/hit            (int note, float velocity) ← 全ヒット汎用
///   /drum/unknown/{note} (int note, float velocity) ← マップ外ノート (Debug.LogWarning)
///   /drum/ping           (int 1) ← テスト用
/// </summary>
public class MidiToOscBridge : MonoBehaviour
{
    [Header("OSC送信設定")]
    [SerializeField] private string oscHost = "127.0.0.1";
    [SerializeField] private int oscPort = 9000;

    [Header("UI参照")]
    [SerializeField] private UnityEngine.UI.InputField ipInputField;
    [SerializeField] private UnityEngine.UI.InputField portInputField;
    [SerializeField] private UnityEngine.UI.Text statusText;

    [Header("ドラムパッド モニター")]
    [SerializeField] private DrumPadUI[] drumPadUIs;

    // --- ドラムマップ (MIDI Note → OSCサブパス) ---
    // Aerodrums 2 実機マッピング準拠
    // OSCアドレス = "/drum/" + value
    private static readonly Dictionary<int, string> DrumMap = new Dictionary<int, string>
    {
        // Kick
        { 36, "kick" },

        // Snare
        {  6, "snare" },
        { 37, "snare/rimshot" },
        { 42, "crossstick" },

        // Toms
        { 71, "tom/8" },
        { 72, "tom/8/rim" },
        { 69, "tom/12" },
        { 70, "tom/12/rim" },
        { 67, "tom/14" },
        { 68, "tom/14/rim" },
        { 65, "tom/16" },
        { 66, "tom/16/rim" },

        // Hi-Hat
        {  8, "hihat/closed" },
        {  7, "hihat/closed/edge" },
        {  0, "hihat/open" },
        { 48, "hihat/pedal" },
        { 59, "hihat/splash" },

        // Crash / Splash / China / Stack
        { 77, "crash/1" },
        { 79, "crash/2" },
        { 81, "crash/3" },
        { 89, "splash" },
        { 91, "china" },
        { 93, "stack" },

        // Ride
        {  4, "ride" },
        { 61, "ride/bell" },

        // Cowbell
        { 47, "cowbell" },
    };

    // --- ドラムパッドUIルックアップ ---
    private Dictionary<int, DrumPadUI> _padUIMap;

    private OscClient _client;
    private int _totalHits;

    // ============================
    // ライフサイクル
    // ============================

    void OnEnable()
    {
        CreateClient();
        BuildPadUIMap();

        // Minisデバイス接続/切断を監視
        InputSystem.onDeviceChange += OnDeviceChange;

        // 認識済み全デバイスをログ出力（Aerodrums 2 のチャンネル分割確認用）
        foreach (var device in InputSystem.devices)
        {
            Debug.Log($"[INPUT DEVICE] {device.name} type={device.GetType().Name}");
            if (device is Minis.MidiDevice midi)
                Debug.Log($"[MIDI] ch={midi.channel} product={midi.description.product}");
        }

        // 既に接続済みの全MIDIデバイスにリスナーを登録
        // Minisは複数チャンネルを別デバイスとして扱うため全件ループが必要
        foreach (var device in InputSystem.devices)
        {
            if (device is Minis.MidiDevice midi)
                RegisterMidiDevice(midi);
        }

        // UIイベント
        if (ipInputField != null)
        {
            ipInputField.text = oscHost;
            ipInputField.onEndEdit.AddListener(OnIpChanged);
        }
        if (portInputField != null)
        {
            portInputField.text = oscPort.ToString();
            portInputField.onEndEdit.AddListener(OnPortChanged);
        }

        UpdateStatus("待機中...");
    }

    void OnDisable()
    {
        InputSystem.onDeviceChange -= OnDeviceChange;

        foreach (var device in InputSystem.devices)
        {
            if (device is Minis.MidiDevice midi)
                UnregisterMidiDevice(midi);
        }

        DestroyClient();
    }

    // ============================
    // MIDIデバイス管理
    // ============================

    private void OnDeviceChange(InputDevice device, InputDeviceChange change)
    {
        if (!(device is Minis.MidiDevice midi)) return;

        switch (change)
        {
            case InputDeviceChange.Added:
                RegisterMidiDevice(midi);
                UpdateStatus($"MIDI接続: {midi.description.product}");
                break;
            case InputDeviceChange.Removed:
                UnregisterMidiDevice(midi);
                UpdateStatus("MIDI切断");
                break;
        }
    }

    private void RegisterMidiDevice(Minis.MidiDevice midi)
    {
        midi.onWillNoteOn += OnNoteOn;
        Debug.Log($"[MIDI] デバイス登録: {midi.description.product}");
    }

    private void UnregisterMidiDevice(Minis.MidiDevice midi)
    {
        midi.onWillNoteOn -= OnNoteOn;
    }

    // ============================
    // MIDIノート受信 → OSC送信
    // ============================

    private void OnNoteOn(Minis.MidiNoteControl note, float velocity)
    {
        int noteNumber = note.noteNumber;

        // ドラムマップからOSCアドレスを決定
        string address;
        string drumName;
        if (DrumMap.TryGetValue(noteNumber, out string subPath))
        {
            drumName = subPath;
            address  = $"/drum/{subPath}";
        }
        else
        {
            // マップ外ノート → /drum/unknown/{note} で送信 & 警告ログ
            drumName = $"unknown/{noteNumber}";
            address  = $"/drum/unknown/{noteNumber}";
            Debug.LogWarning($"[MIDI] 未マップノート: note={noteNumber} vel={velocity:F2} → {address}");
        }

        // 個別OSCパス送信
        _client.Send(address, noteNumber, velocity);

        // 汎用パス送信: /drum/hit (全ヒット)
        _client.Send("/drum/hit", noteNumber, velocity);

        // カウントとログ
        _totalHits++;
        string log = $"{drumName.ToUpper()} vel:{velocity:F2} → {oscHost}:{oscPort}";
        UpdateStatus(log);
        Debug.Log($"[OSC→] {address} note={noteNumber} vel={velocity:F2}");

        // UIパッドのフラッシュ
        if (_padUIMap != null && _padUIMap.ContainsKey(noteNumber))
        {
            _padUIMap[noteNumber].Flash(velocity);
        }
    }

    // ============================
    // OSCクライアント管理
    // ============================

    private void CreateClient()
    {
        DestroyClient();
        _client = new OscClient(oscHost, oscPort);
        Debug.Log($"[OSC] クライアント作成: {oscHost}:{oscPort}");
    }

    private void DestroyClient()
    {
        if (_client != null)
        {
            _client.Dispose();
            _client = null;
        }
    }

    // ============================
    // UI連携
    // ============================

    private void OnIpChanged(string newIp)
    {
        if (string.IsNullOrWhiteSpace(newIp)) return;
        oscHost = newIp.Trim();
        CreateClient();
        UpdateStatus($"IP変更: {oscHost}:{oscPort}");
    }

    private void OnPortChanged(string newPort)
    {
        if (int.TryParse(newPort, out int port) && port > 0 && port <= 65535)
        {
            oscPort = port;
            CreateClient();
            UpdateStatus($"Port変更: {oscHost}:{oscPort}");
        }
    }

    private void UpdateStatus(string msg)
    {
        if (statusText != null)
            statusText.text = $"[{_totalHits}] {msg}";
    }

    /// <summary>
    /// UIのTEST PINGボタンから呼ぶ
    /// </summary>
    public void SendTestPing()
    {
        if (_client == null) CreateClient();
        _client.Send("/drum/ping", 1);
        UpdateStatus($"PING送信 → {oscHost}:{oscPort}");
        Debug.Log($"[OSC] Ping → {oscHost}:{oscPort}");
    }

    // ============================
    // ドラムパッドUI マップ構築
    // ============================

    private void BuildPadUIMap()
    {
        _padUIMap = new Dictionary<int, DrumPadUI>();
        if (drumPadUIs == null) return;

        foreach (var pad in drumPadUIs)
        {
            if (pad != null && !_padUIMap.ContainsKey(pad.midiNote))
            {
                _padUIMap[pad.midiNote] = pad;
            }
        }
    }
}
