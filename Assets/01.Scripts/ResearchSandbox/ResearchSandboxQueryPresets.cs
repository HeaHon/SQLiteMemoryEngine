using UnityEngine;

// V1 query presets used by the manual sandbox.
public static class ResearchSandboxQueryPresets
{
    public static string GetCaseQuery(DataShape shape, DataScale scale, DataComplexity complexity, char caseType)
    {
        int maxId = (int)scale;
        int midId = Mathf.Max(1, maxId / 2);

        if (shape == DataShape.Document)
        {
            switch (complexity)
            {
                case DataComplexity.C1_Low:
                    if (caseType == 'A') return $"SELECT * FROM Doc_Item_C1 WHERE item_id = {midId}";
                    if (caseType == 'B') return "SELECT * FROM Doc_Item_C1 WHERE rarity >= 3 AND atk >= 100";
                    if (caseType == 'C') return "SELECT i.item_id, i.name, t.tag_name FROM Doc_Item_C1 i JOIN Doc_Item_Tag_C1 t ON i.item_id = t.item_id WHERE i.item_id = 1";
                    if (caseType == 'D') return $"SELECT price FROM Doc_Item_C1 WHERE item_id = {midId}";
                    break;
                case DataComplexity.C2_Mid:
                    if (caseType == 'A') return $"SELECT * FROM Doc_Char_C2 WHERE character_id = {midId}";
                    if (caseType == 'B') return "SELECT * FROM Doc_Char_C2 WHERE level >= 50";
                    if (caseType == 'C') return "SELECT c.character_id, c.name, inv.instance_id, inv.item_name FROM Doc_Char_C2 c JOIN Doc_Inv_C2 inv ON c.character_id = inv.character_id WHERE c.character_id = 1";
                    if (caseType == 'D') return $"SELECT cur_hp FROM Doc_Char_C2 WHERE character_id = {midId}";
                    break;
                case DataComplexity.C3_High:
                    if (caseType == 'A') return $"SELECT * FROM Doc_User_C3 WHERE user_id = {midId}";
                    if (caseType == 'B') return "SELECT * FROM Doc_User_C3 WHERE user_id <= 20";
                    if (caseType == 'C') return "SELECT u.user_id, u.account_name, c.character_id, inv.instance_id FROM Doc_User_C3 u JOIN Doc_Char_C3 c ON u.user_id = c.user_id JOIN Doc_Inv_C3 inv ON c.character_id = inv.character_id WHERE u.user_id = 1";
                    if (caseType == 'D') return $"SELECT account_name FROM Doc_User_C3 WHERE user_id = {midId}";
                    break;
            }
            return "SELECT 1";
        }

        if (shape == DataShape.Sparse)
        {
            switch (complexity)
            {
                case DataComplexity.C1_Low:
                    if (caseType == 'A') return $"SELECT * FROM Sparse_Item_C1 WHERE item_id = {midId}";
                    if (caseType == 'B') return "SELECT * FROM Sparse_Item_C1 WHERE item_type = 'WEAPON'";
                    if (caseType == 'C') return "SELECT i.item_id, i.name, a.attr_key, a.attr_value FROM Sparse_Item_C1 i JOIN Sparse_Attr a ON i.item_id = a.owner_id WHERE i.item_id = 1";
                    if (caseType == 'D') return $"SELECT name FROM Sparse_Item_C1 WHERE item_id = {midId}";
                    break;
                case DataComplexity.C2_Mid:
                    if (caseType == 'A') return $"SELECT * FROM Sparse_Entity_C2 WHERE entity_id = {midId}";
                    if (caseType == 'B') return "SELECT * FROM Sparse_Entity_C2 WHERE category = 'HERO'";
                    if (caseType == 'C') return "SELECT e.entity_id, e.name, a.attr_key, a.attr_value FROM Sparse_Entity_C2 e JOIN Sparse_Attr a ON e.entity_id = a.owner_id WHERE e.entity_id = 1";
                    if (caseType == 'D') return $"SELECT category FROM Sparse_Entity_C2 WHERE entity_id = {midId}";
                    break;
                case DataComplexity.C3_High:
                    if (caseType == 'A') return $"SELECT * FROM Sparse_Event_C3 WHERE event_id = 'EV_{midId:D8}'";
                    if (caseType == 'B') return "SELECT * FROM Sparse_Event_C3 WHERE user_id = 1 AND event_type = 'COMBAT'";
                    if (caseType == 'C') return "SELECT e.event_id, e.event_type, p.payload_key, p.payload_value FROM Sparse_Event_C3 e JOIN Sparse_Event_Payload p ON e.event_id = p.event_id WHERE e.event_id = 'EV_00000001'";
                    if (caseType == 'D') return $"SELECT event_type FROM Sparse_Event_C3 WHERE event_id = 'EV_{midId:D8}'";
                    break;
            }
            return "SELECT 1";
        }

        // Relational
        switch (complexity)
        {
            case DataComplexity.C1_Low:
                if (caseType == 'A') return $"SELECT * FROM RelMasterItem_C1 WHERE item_id = {midId}";
                if (caseType == 'B') return "SELECT * FROM RelMasterItem_C1 WHERE rarity >= 3 AND atk >= 100";
                if (caseType == 'C') return "";
                if (caseType == 'D') return $"SELECT price FROM RelMasterItem_C1 WHERE item_id = {midId}";
                break;

            case DataComplexity.C2_Mid:
                if (caseType == 'A') return $"SELECT * FROM RelMasterItem_C2 WHERE item_id = {midId}";
                if (caseType == 'B') return "SELECT * FROM RelMasterItem_C2 WHERE req_level >= 10 AND rarity >= 3";
                if (caseType == 'C') return "SELECT c.character_id, c.name AS character_name, i.item_id, i.name AS item_name, inv.instance_id, inv.quantity FROM RelRuntimeInventory_C2 inv JOIN RelRuntimeCharacter_C2 c ON inv.character_id = c.character_id JOIN RelMasterItem_C2 i ON inv.item_id = i.item_id WHERE c.character_id = 1 ORDER BY inv.instance_id";
                if (caseType == 'D') return $"SELECT base_atk FROM RelMasterItem_C2 WHERE item_id = {midId}";
                break;

            case DataComplexity.C3_High:
                if (caseType == 'A') return $"SELECT * FROM RelMasterItem_C3 WHERE item_id = {midId}";
                if (caseType == 'B') return "SELECT * FROM RelMasterItem_C3 WHERE rarity >= 4";
                if (caseType == 'C') return "SELECT u.user_id, u.account_name, c.character_id, c.name AS character_name, i.item_id, i.name AS item_name, inv.instance_id, e.effect_type FROM RelSystemUser_C3 u JOIN RelRuntimeCharacter_C3 c ON c.user_id = u.user_id JOIN RelRuntimeInventory_C3 inv ON inv.character_id = c.character_id JOIN RelMasterItem_C3 i ON i.item_id = inv.item_id LEFT JOIN RelItemEffectLink_C3 l ON l.item_id = i.item_id LEFT JOIN RelMasterEffect_C3 e ON e.effect_id = l.effect_id WHERE u.user_id = 1 ORDER BY inv.instance_id";
                if (caseType == 'D') return $"SELECT name FROM RelMasterItem_C3 WHERE item_id = {midId}";
                break;
        }
        return "SELECT 1";
    }

}
