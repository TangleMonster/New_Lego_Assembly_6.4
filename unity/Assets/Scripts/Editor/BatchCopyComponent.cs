using HighlightPlus;
using UnityEngine;
using UnityEditor;
using UnityEditorInternal;

public class BatchCopyComponent
{
    [MenuItem("Tools/Batch Copy Component With Profile")]
    static void BatchCopy()
    {
        GameObject[] selected = Selection.gameObjects;
        
        if (selected.Length < 2)
        {
            Debug.LogError("Please select at least 2 objects: the first is the template, the rest are targets.");
            return;
        }

        GameObject sourceObject = selected[0];

        // Replace with your actual component type
        Component sourceComp = sourceObject.GetComponent<HighlightEffect>();

        if (sourceComp == null)
        {
            Debug.LogError("Target component not found on the template object.");
            return;
        }

        for (int i = 1; i < selected.Length; i++)
        {
            GameObject target = selected[i];

            if (target.GetComponent(sourceComp.GetType()) != null)
            {
                Debug.Log($"{target.name} already has this component, skipping.");
                continue;
            }

            ComponentUtility.CopyComponent(sourceComp);
            ComponentUtility.PasteComponentAsNew(target);

            Debug.Log($"✓ Component added to {target.name}");
        }

        Debug.Log($"Done! Processed {selected.Length - 1} target object(s).");
    }
}
