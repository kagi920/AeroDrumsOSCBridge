using UnityEngine;
using UnityEngine.UI;

/// <summary>
/// ドラムパッド1個分のUI表示コンポーネント。
/// CanvasのImage（円形）にアタッチして使う。
/// MIDI受信時にFlash()を呼ぶと光って戻る。
/// </summary>
public class DrumPadUI : MonoBehaviour
{
    [Header("MIDIノート番号")]
    [Tooltip("このパッドが対応するMIDI Note Number")]
    public int midiNote = 36;

    [Header("表示名")]
    [Tooltip("パッド名（KICK, SNARE等）")]
    public string padName = "KICK";

    [Header("参照")]
    [SerializeField] private Image padImage;
    [SerializeField] private Text nameText;
    [SerializeField] private Text velocityText;

    [Header("見た目")]
    [SerializeField] private Color baseColor = new Color(0.15f, 0.15f, 0.2f, 1f);
    [SerializeField] private Color flashColor = new Color(0f, 1f, 0.85f, 1f);
    [SerializeField] private float flashDuration = 0.2f;

    private float _flashTimer;
    private float _lastVelocity;

    void Start()
    {
        if (padImage == null) padImage = GetComponent<Image>();
        if (nameText != null) nameText.text = padName;
        if (velocityText != null) velocityText.text = "---";
        if (padImage != null) padImage.color = baseColor;
    }

    void Update()
    {
        if (_flashTimer <= 0f) return;

        _flashTimer -= Time.deltaTime;
        float t = Mathf.Clamp01(_flashTimer / flashDuration);

        if (padImage != null)
        {
            // velocityに応じてフラッシュの明るさを変える
            Color target = Color.Lerp(flashColor, Color.white, _lastVelocity * 0.5f);
            padImage.color = Color.Lerp(baseColor, target, t);
        }
    }

    /// <summary>
    /// MidiToOscBridgeから呼ばれる。
    /// velocity: 0.0-1.0（Minis正規化済み）
    /// </summary>
    public void Flash(float velocity)
    {
        _flashTimer = flashDuration;
        _lastVelocity = velocity;

        if (velocityText != null)
            velocityText.text = $"{velocity:F2}";
    }
}
