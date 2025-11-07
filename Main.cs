using Duckov.Utilities;
using HarmonyLib;
using System;
using System.Collections.Generic;
using System.Reflection;
using System.Reflection.Emit;
using UnityEngine;

namespace FixMeleeRangeBugMod
{
    public class ModBehaviour : Duckov.Modding.ModBehaviour
    {
        private Harmony harmony;

        private void OnEnable()
        {
            harmony = new Harmony("Null993.FixMeleeRangeBug");
            harmony.PatchAll();
            Debug.Log("[FixMeleeRangeBugMod] Mod enabled and patches applied.");
        }

        private void OnDisable()
        {
            harmony?.UnpatchAll("Null993.FixMeleeRangeBug");
            Debug.Log("[FixMeleeRangeBugMod] Mod disabled and patches removed.");
        }
    }

    [HarmonyPatch(typeof(ItemAgent_MeleeWeapon), "UpdateColliders")]
    public static class Fix_UpdateColliders
    {
        [HarmonyPrefix]
        private static bool Prefix(ItemAgent_MeleeWeapon __instance, ref int __result)
        {
            try
            {
                if (__instance == null)
                {
                    Debug.LogError("[FixMeleeRangeBugMod] __instance is null!");
                    return true;
                }

                // colliders 缓存
                var collidersField = AccessTools.Field(typeof(ItemAgent_MeleeWeapon), "colliders");
                Collider[] colliders = collidersField?.GetValue(__instance) as Collider[];

                if (colliders == null)
                {
                    colliders = new Collider[6];
                    collidersField?.SetValue(__instance, colliders);
                    Debug.Log("[FixMeleeRangeBugMod] Created new collider buffer.");
                }

                // 获取 holder
                var holderField = AccessTools.Field(typeof(DuckovItemAgent), "holder");
                var holder = holderField?.GetValue(__instance) as CharacterMainControl;

                if (holder == null)
                {
                    Debug.LogWarning("[FixMeleeRangeBugMod] Holder is null — melee weapon likely not initialized yet.");
                    __result = 0;
                    return false;
                }

                // 攻击范围：优先字段，其次属性
                float attackRange = 1.0f;
                var rangeField = AccessTools.Field(typeof(ItemAgent_MeleeWeapon), "AttackRange");
                if (rangeField != null)
                {
                    attackRange = (float)rangeField.GetValue(__instance);
                }
                else
                {
                    var rangeProp = AccessTools.Property(typeof(ItemAgent_MeleeWeapon), "AttackRange");
                    if (rangeProp != null)
                        attackRange = (float)rangeProp.GetValue(__instance);
                }

                if (attackRange <= 0f)
                {
                    Debug.LogWarning($"[FixMeleeRangeBugMod] Invalid attack range ({attackRange}), using default 1.0f");
                    attackRange = 1.0f;
                }

                // 方向容错
                Vector3 aimDir = Vector3.forward;
                try
                {
                    aimDir = holder.CurrentAimDirection;
                }
                catch
                {
                    Debug.LogWarning("[FixMeleeRangeBugMod] Holder.CurrentAimDirection unavailable — using forward vector.");
                }

                Vector3 attackOrigin = holder.transform.position + aimDir * 0.3f;

                int count = Physics.OverlapSphereNonAlloc(
                    attackOrigin,
                    attackRange,
                    colliders,
                    GameplayDataSettings.Layers.damageReceiverLayerMask
                );

                Debug.Log($"[FixMeleeRangeBugMod] OverlapSphere at {attackOrigin} (r={attackRange}) => {count} targets");

                __result = count;
                return false;
            }
            catch (Exception e)
            {
                Debug.LogError($"[FixMeleeRangeBugMod] UpdateColliders patch failed: {e}");
                return true; // 出错时执行原始函数兜底
            }
        }
    }

    [HarmonyPatch(typeof(ItemAgent_MeleeWeapon), "CheckCollidersInRange")]
    public static class Fix_CheckCollidersInRange_Transpiler
    {
        // Transpiler：将对 Vector3.Angle 的调用替换为 SafeAngle
        static IEnumerable<CodeInstruction> Transpiler(IEnumerable<CodeInstruction> instructions, ILGenerator il)
        {
            var angleMethod = AccessTools.Method(typeof(Vector3), "Angle", new Type[] { typeof(Vector3), typeof(Vector3) });
            var safeAngleMethod = AccessTools.Method(typeof(Fix_CheckCollidersInRange_Transpiler), nameof(SafeAngle));

            foreach (var instr in instructions)
            {
                // 找到对 Vector3.Angle 的调用并替换为 SafeAngle
                if (instr.opcode == OpCodes.Call || instr.opcode == OpCodes.Callvirt)
                {
                    if (instr.operand is MethodInfo mi && mi == angleMethod)
                    {
                        // 将调用改为 SafeAngle(Vector3, Vector3)
                        yield return new CodeInstruction(OpCodes.Call, safeAngleMethod);
                        continue;
                    }
                }

                
                yield return instr;
            }
        }

        /// <summary>
        /// 替代 Vector3.Angle 的安全方法：
        /// - 若向量长度非常小（贴身/重叠），返回 0（视为正前方，能命中）
        /// - 否则返回 Vector3.Angle 的正常值
        /// </summary>
        public static float SafeAngle(Vector3 vec, Vector3 aimDir)
        {
            // 忽略垂直分量（和游戏中原逻辑一致）
            vec.y = 0f;
            // 使用平方距离避免开方
            float sqr = vec.sqrMagnitude;
            // 阈值可调（0.6 -> sqr = 0.36）
            const float closeDist = 0.6f;
            const float closeSqr = closeDist * closeDist;

            if (sqr <= closeSqr)
            {
                // 贴身：返回 0，使后续的 "Angle < 90" 判断通过
                return 0f;
            }

            // 非贴身：正常计算角度（不要 normalize，Vector3.Angle 内部处理）
            return Vector3.Angle(vec, aimDir);
        }
    }
}
