using System;
using SQLiteMemoryEngine.ResearchIntegration;
using UnityEngine;
using UnityEngine.UI;

/// <summary>EntityView 프리팹의 표시 전용 컴포넌트. 값은 항상 PlaySession이 돌려준 EntityView 구조체이며 이 컴포넌트는 상태를 소유하지 않는다.</summary>
public sealed class EntityViewItem : MonoBehaviour
{
    public Image body; public Text label; public Button select; public Slider hpBar;
    public Color alive = new Color(0.25f, 0.65f, 0.35f), dead = new Color(0.45f, 0.2f, 0.2f), selectedColor = new Color(0.95f, 0.8f, 0.2f);

    public void Bind(int id, Action onSelect) { if (select != null) select.onClick.AddListener(() => onSelect()); name = "Entity_" + id; }

    public void Show(EntityView v, bool isSelected, Vector2 anchoredPosition)
    {
        ((RectTransform)transform).anchoredPosition = anchoredPosition;
        if (label != null) label.text = $"{v.EntityId}\n{v.Hp}/{v.MaxHp}";
        if (hpBar != null) { hpBar.maxValue = Mathf.Max(1, v.MaxHp); hpBar.value = v.Hp; }
        if (body != null) body.color = isSelected ? selectedColor : (v.Alive ? alive : dead);
    }
}
