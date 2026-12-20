using UnityEngine;
using UnityEngine.UI;
using UnityEngine.EventSystems;

#if UNITY_EDITOR
using UnityEditor;
#endif

public class FocusUI : MonoBehaviour
{
    public Color debugColor = Color.green; // Color for the debug draw

    [Tooltip("Log each time this component picks a new selected UI element.")]
    public bool logSelection;

    // Reused by IsWithinBounds, which runs every frame.
    private readonly Vector3[] childCorners = new Vector3[4];
    private readonly Vector3[] parentCorners = new Vector3[4];

    // Reused copy of the UI system's list of active selectables.
    private Selectable[] selectables = new Selectable[16];

    void Update()
    {
        UpdateSelectedUIElement();
    }

    bool IsCurrentSelectedInvalid()
    {
        // Not "?.", which treats a destroyed object as valid and then throws.
        GameObject selectedObject = EventSystem.current.currentSelectedGameObject;
        Selectable currentSelected = selectedObject ? selectedObject.GetComponent<Selectable>() : null;
        return currentSelected == null || !currentSelected.gameObject.activeInHierarchy || !IsVisible(currentSelected);
    }

    void UpdateSelectedUIElement()
    {
        if (IsCurrentSelectedInvalid())
        {
            Selectable upperLeftSelectable = FindUpperLeftSelectable();
            if (upperLeftSelectable != null)
            {
                EventSystem.current.SetSelectedGameObject(upperLeftSelectable.gameObject);
                if (logSelection)
                    Debug.Log($"{upperLeftSelectable.gameObject.name} is now selected.", upperLeftSelectable);
            }
        }
    }

    // Fills the selectables array and returns how many entries are valid.
    int GetActiveSelectables()
    {
        if (selectables.Length < Selectable.allSelectableCount)
            selectables = new Selectable[Selectable.allSelectableCount];

        return Selectable.AllSelectablesNoAlloc(selectables);
    }

    public bool IsWithinBounds(RectTransform child, RectTransform parent)
    {
        child.GetWorldCorners(childCorners);
        parent.GetWorldCorners(parentCorners);

        // Convert corners into a bounding box (Rect) in screen space
        Rect childRect = GetScreenSpaceRect(childCorners);
        Rect parentRect = GetScreenSpaceRect(parentCorners);

        return childRect.Overlaps(parentRect);
    }

    private Rect GetScreenSpaceRect(Vector3[] corners)
    {
        Vector3 bottomLeft = corners[0];
        Vector3 topRight = corners[2];

        return new Rect(bottomLeft.x, bottomLeft.y, topRight.x - bottomLeft.x, topRight.y - bottomLeft.y);
    }

    bool IsVisible(Selectable selectable)
    {
        RectTransform childRectTransform = selectable.GetComponent<RectTransform>();
        Canvas canvas = selectable.GetComponentInParent<Canvas>();
        return canvas != null && IsWithinBounds(childRectTransform, canvas.GetComponent<RectTransform>());
    }

    Selectable FindUpperLeftSelectable()
    {
        Selectable upperLeftSelectable = null;
        Vector2 upperLeftPosition = new Vector2(float.MaxValue, float.MinValue);

        int count = GetActiveSelectables();
        for (int i = 0; i < count; i++)
        {
            Selectable selectable = selectables[i];
            if (!IsVisible(selectable))
                continue;

            RectTransform rectTransform = selectable.GetComponent<RectTransform>();
            var canvasPoint = rectTransform.position;
            if (canvasPoint.y > upperLeftPosition.y || 
                (canvasPoint.y >= upperLeftPosition.y && canvasPoint.x < upperLeftPosition.x))
            {
                upperLeftPosition = canvasPoint;
                upperLeftSelectable = selectable;
            }
        }

        return upperLeftSelectable;
    }

    void OnDrawGizmos()
    {
        if (!Application.isPlaying) return;

        int count = GetActiveSelectables();
        for (int i = 0; i < count; i++)
        {
            Selectable selectable = selectables[i];
            if (IsVisible(selectable))
            {
                RectTransform rectTransform = selectable.GetComponent<RectTransform>();
                if (rectTransform != null)
                {
                    Vector3[] worldCorners = new Vector3[4];
                    rectTransform.GetWorldCorners(worldCorners);
                    DrawRectDebug(worldCorners);
                    DrawPositionDebug(rectTransform);
                }
            }
        }
    }

    void DrawRectDebug(Vector3[] corners)
    {
        Debug.DrawLine(corners[0], corners[1], debugColor);
        Debug.DrawLine(corners[1], corners[2], debugColor);
        Debug.DrawLine(corners[2], corners[3], debugColor);
        Debug.DrawLine(corners[3], corners[0], debugColor);
    }

    void DrawPositionDebug(RectTransform rectTransform)
    {
#if UNITY_EDITOR
        Vector3 position = rectTransform.position;
        Handles.Label(position, $"Canvas Pos: {position}");
#endif
    }
}
