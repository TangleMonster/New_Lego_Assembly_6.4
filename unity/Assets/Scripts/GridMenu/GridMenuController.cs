using UnityEngine;
using UnityEngine.UI;

namespace LegoAssembly
{
    /// <summary>
    /// Attach to the root object of GridMenuExample3x3.
    /// Automatically adds ButtonColorEffect to all child buttons,
    /// and binds the first button to the "hide Cube" feature.
    /// </summary>
    public class GridMenuController : MonoBehaviour
    {
        [Tooltip("The Cube to hide after clicking the first button")]
        [SerializeField] private GameObject _cubeToHide;

        private void Start()
        {
            // Find all Toggles (i.e. all buttons)
            Toggle[] buttons = GetComponentsInChildren<Toggle>(true);

            for (int i = 0; i < buttons.Length; i++)
            {
                GameObject go = buttons[i].gameObject;

                // Automatically add the color effect (skip if already present)
                if (go.GetComponent<ButtonColorEffect>() == null)
                    go.AddComponent<ButtonColorEffect>();

                // Additionally bind "hide Cube" to the first button
                if (i == 0)
                    BindCubeToggle(buttons[i]);
            }
        }

        private void BindCubeToggle(Toggle button)
        {
            if (_cubeToHide == null)
            {
                Debug.LogWarning("[GridMenuController] _cubeToHide is not assigned. Please drag a Cube object into the Inspector.");
                return;
            }

            // isOn = true  → hide Cube
            // isOn = false → show Cube (click again to restore)
            button.onValueChanged.AddListener(isOn =>
            {
                _cubeToHide.SetActive(!isOn);
            });
        }
    }
}
