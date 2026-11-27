using UnityEngine;
using UnityEngine.UI;
using TMPro;
using System.Collections;
using System.Threading.Tasks;
// using Whisper;
// using Whisper.Utils;
// NOTE: Whisper package is not installed. This script is disabled to fix compilation errors.

public class WhisperUnityRecognition : MonoBehaviour
{
    [Header("UI Components")]
    [SerializeField] private Toggle recordButton;
    public TMP_InputField transcriptionField;
    [SerializeField] private TMP_Text statusText;
    
    // NOTE: Whisper-specific settings/state fields were removed while the package is
    // uninstalled to keep the console warning-free. Restore them when re-enabling Whisper.

    void Start()
    {
        // SetupWhisperManager();
        SetupUI();
        UpdateStatus("❌ Whisper package not installed - voice recognition disabled");
    }
    
    void SetupUI()
    {
        if (recordButton != null)
        {
            recordButton.onValueChanged.AddListener(OnRecordToggle);
        }
        else
        {
            Debug.LogWarning("Record button not assigned. Looking for button by tag...");
            GameObject buttonObj = GameObject.FindGameObjectWithTag("RecordButton");
            if (buttonObj != null)
            {
                recordButton = buttonObj.GetComponent<Toggle>();
                if (recordButton != null)
                {
                    recordButton.onValueChanged.AddListener(OnRecordToggle);
                }
            }
        }
        
        if (transcriptionField == null)
        {
            transcriptionField = FindAnyObjectByType<TMP_InputField>();
        }
        
        UpdateStatus("⚠️ Whisper package not installed");
    }
    
    public void OnRecordToggle(bool isOn)
    {
        UpdateStatus("❌ Whisper package not installed - please install Whisper Unity package");
        if (recordButton != null)
            recordButton.isOn = false;
    }
    
    void UpdateStatus(string status)
    {
        if (statusText != null)
        {
            statusText.text = status;
        }
        Debug.LogWarning($"Speech Recognition Status: {status}");
    }
    
    void UpdateTranscription(string text)
    {
        if (transcriptionField != null)
        {
            transcriptionField.text = "Whisper package not installed";
        }
    }
    
    // Public methods for external control (disabled)
    public void StartRecordingExternal()
    {
        UpdateStatus("❌ Whisper package not installed");
    }
    
    public void StopRecordingExternal()
    {
        UpdateStatus("❌ Whisper package not installed");
    }
    
    public bool IsCurrentlyRecording()
    {
        return false;
    }
    
    public bool IsCurrentlyProcessing()
    {
        return false;
    }
    
    // Performance helper methods (disabled)
    public void EnableFastMode()
    {
        UpdateStatus("❌ Whisper package not installed");
    }
    
    public void EnableExtremeSpeedMode()
    {
        UpdateStatus("❌ Whisper package not installed");
    }
    
    public void EnableDebugMode()
    {
        UpdateStatus("❌ Whisper package not installed");
    }
    
    public void EnableQualityMode()
    {
        UpdateStatus("❌ Whisper package not installed");
    }
    
    public float GetLastProcessingTime()
    {
        return 0f;
    }
}