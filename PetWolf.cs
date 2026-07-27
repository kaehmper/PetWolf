using System.Collections.Generic;
using System.Reflection;
using HarmonyLib;
using Rust.Ai.Gen2;
using UnityEngine;
using Oxide.Core.Libraries.Covalence;

namespace Oxide.Plugins 
{
    [Info("PetWolf", "YourName", "1.6.6")]
    [Description("Allows players to tame and command Gen2 AI Wolves (Follow, Stay, Sleep, Attack, Intimidated).")]
    public class PetWolf : RustPlugin
    {
        public enum PetCommand { Follow, Stay, Sleep, Attack, Intimidated }

        public class PetWolfComponent : MonoBehaviour
        {
            public BaseCombatEntity Entity { get; private set; }
            public BasePlayer Owner { get; private set; }
            public LimitedTurnNavAgent NavAgent { get; private set; }
            public PetCommand Command { get; private set; } = PetCommand.Follow;
            public BaseCombatEntity AttackTarget { get; private set; }
            
            public State_Follow FollowState { get; private set; }
            public State_Stay StayState { get; private set; }

            private SenseComponent _senseComp;
            private Wolf2FSM _fsm;

            private float _lastSleepHealTime;
            private float _attackEndTime;

            public static readonly HashSet<PetWolfComponent> ActivePets = new HashSet<PetWolfComponent>();

            public void Initialize(BaseCombatEntity entity, BasePlayer owner, LimitedTurnNavAgent navAgent)
            {
                Entity = entity;
                Owner = owner;
                NavAgent = navAgent;
                FollowState = new State_Follow(entity, navAgent);
                StayState = new State_Stay(navAgent);

                _senseComp = entity.GetComponent<SenseComponent>();
                _fsm = entity.GetComponent<Wolf2FSM>();

                ActivePets.Add(this);

                SetCommand(PetCommand.Follow);
            }

            private void OnDestroy()
            {
                ActivePets.Remove(this);
            }

            private void Update()
            {
                if (Entity == null || Entity.IsDestroyed || Entity.IsDead() || Owner == null || Owner.IsDead())
                {
                    Destroy(this);
                    return;
                }

                if (Command == PetCommand.Sleep)
                {
                    if (Time.time - _lastSleepHealTime >= 1800f)
                    {
                        _lastSleepHealTime = Time.time;
                        if (Entity != null && !Entity.IsDead())
                        {
                            Entity.Heal(5f);
                        }
                    }
                }
                else if (Command == PetCommand.Attack)
                {
                    if (Time.time >= _attackEndTime)
                    {
                        SetCommand(PetCommand.Follow);
                        if (Owner != null && Owner.IsConnected)
                        {
                            Owner.ChatMessage("Your wolf has finished its attack and is returning.");
                        }
                    }
                }
            }

            public void SetCommand(PetCommand cmd, BaseCombatEntity target = null, float duration = 0f)
            {
                Command = cmd;

                if (cmd == PetCommand.Attack)
                {
                    AttackTarget = target;
                    _attackEndTime = Time.time + duration;
                }
                else
                {
                    AttackTarget = null;
                }

                if (_fsm == null) return;

                if (Command != PetCommand.Attack)
                {
                    if (_senseComp != null && _senseComp.Target != null)
                    {
                        _senseComp.ClearTarget(true);
                        _senseComp.ForgetAllNoises();
                    }
                }

                switch (Command)
                {
                    case PetCommand.Follow:
                        if (_fsm.CurrentState != FollowState) _fsm.SetState(FollowState);
                        break;

                    case PetCommand.Stay:
                        if (_fsm.CurrentState != StayState) _fsm.SetState(StayState);
                        break;

                    case PetCommand.Sleep:
                        if (_fsm.CurrentState != _fsm.sleep)
                        {
                            _fsm.SetState(_fsm.sleep);
                        }
                        
                        if (PetWolf._animLoopDurationField != null && _fsm.CurrentState == _fsm.sleep)
                        {
                            PetWolf._animLoopDurationField.SetValue(_fsm.sleep, 9999f);
                        }

                        if (NavAgent != null && NavAgent.IsFollowingPath)
                        {
                            NavAgent.ResetPath();
                        }
                        _lastSleepHealTime = Time.time;
                        break;

                    case PetCommand.Intimidated:
                        if (_fsm.CurrentState != _fsm.intimidated)
                        {
                            _fsm.SetState(_fsm.intimidated);
                        }

                        if (NavAgent != null && NavAgent.IsFollowingPath)
                        {
                            NavAgent.ResetPath();
                        }
                        break;

                    case PetCommand.Attack:
                        if (AttackTarget == null || AttackTarget.IsDead())
                        {
                            SetCommand(PetCommand.Follow);
                        }
                        else
                        {
                            bool isPeaceful = _fsm.CurrentState == FollowState ||
                                              _fsm.CurrentState == StayState ||
                                              _fsm.CurrentState == _fsm.sleep ||
                                              _fsm.CurrentState == _fsm.intimidated ||
                                              _fsm.CurrentState == _fsm.roam ||
                                              _fsm.CurrentState == _fsm.randomIdle;
                            
                            if (isPeaceful)
                            {
                                _fsm.SetState(_fsm.charge);
                            }
                        }
                        break;
                }
            }
        }

        public static FieldInfo _animLoopDurationField;
        private Harmony _harmony;

        private void Init()
        {
            _animLoopDurationField = typeof(State_PlayAnimLoop).GetField("duration", BindingFlags.NonPublic | BindingFlags.Instance);
            _harmony = new Harmony("com.yourname.petwolves");
            _harmony.PatchAll();
        }

        private void Unload()
        {
            foreach (var pet in new List<PetWolfComponent>(PetWolfComponent.ActivePets))
            {
                if (pet != null)
                {
                    UnityEngine.Object.Destroy(pet);
                }
            }
            _harmony?.UnpatchAll("com.yourname.petwolves");
        }

        #region Helper Methods

        private BaseCombatEntity GetLookEntity(BasePlayer player, float maxDist = 30f)
        {
            if (Physics.Raycast(player.eyes.HeadRay(), out RaycastHit hit, maxDist, Physics.DefaultRaycastLayers))
            {
                return hit.GetEntity() as BaseCombatEntity;
            }
            return null;
        }

        private List<PetWolfComponent> GetPlayerPets(BasePlayer player)
        {
            List<PetWolfComponent> pets = new List<PetWolfComponent>();
            foreach (var pet in PetWolfComponent.ActivePets)
            {
                if (pet.Owner == player) pets.Add(pet);
            }
            return pets;
        }

        #endregion

        #region Chat Commands

        [ChatCommand("tame")]
        private void CmdTame(BasePlayer player, string command, string[] args)
        {
            var target = GetLookEntity(player, 15f);
            
            if (target != null && !target.IsDead() && target.ShortPrefabName.Contains("wolf2"))
            {
                if (target.TryGetComponent<PetWolfComponent>(out var existingPet))
                {
                    UnityEngine.Object.Destroy(existingPet);
                    player.ChatMessage("You released the wolf back into the wild.");
                }
                else
                {
                    var navAgent = target.GetComponent<LimitedTurnNavAgent>();
                    var petComp = target.gameObject.AddComponent<PetWolfComponent>();
                    petComp.Initialize(target, player, navAgent);
                    target.GetComponent<BlackboardComponent>()?.Clear();
                    
                    player.ChatMessage("You tamed a pet wolf! It will now follow you peacefully.");
                }
            }
            else
            {
                player.ChatMessage("You are not looking at a living Gen2 wolf.");
            }
        }

        [ChatCommand("follow")]
        private void CmdFollow(BasePlayer player, string command, string[] args)
        {
            var pets = GetPlayerPets(player);
            if (pets.Count > 0)
            {
                foreach (var pet in pets) pet.SetCommand(PetCommand.Follow);
                player.ChatMessage($"Commanded {pets.Count} wolf(s) to follow.");
            }
            else player.ChatMessage("You don't have any pet wolves.");
        }

        [ChatCommand("stay")]
        private void CmdStay(BasePlayer player, string command, string[] args)
        {
            var pets = GetPlayerPets(player);
            if (pets.Count > 0)
            {
                foreach (var pet in pets) pet.SetCommand(PetCommand.Stay);
                player.ChatMessage($"Commanded {pets.Count} wolf(s) to stay.");
            }
            else player.ChatMessage("You don't have any pet wolves.");
        }

        [ChatCommand("sleep")]
        private void CmdSleep(BasePlayer player, string command, string[] args)
        {
            var pets = GetPlayerPets(player);
            if (pets.Count > 0)
            {
                foreach (var pet in pets)
                {
                    pet.SetCommand(PetCommand.Sleep);
                }
                player.ChatMessage($"Commanded {pets.Count} wolf(s) to sleep.");
            }
            else player.ChatMessage("You don't have any pet wolves.");
        }

        [ChatCommand("intimidated")]
        private void CmdIntimidated(BasePlayer player, string command, string[] args)
        {
            var pets = GetPlayerPets(player);
            if (pets.Count > 0)
            {
                foreach (var pet in pets)
                {
                    pet.SetCommand(PetCommand.Intimidated);
                }
                player.ChatMessage($"Commanded {pets.Count} wolf(s) to act intimidated.");
            }
            else player.ChatMessage("You don't have any pet wolves.");
        }

        [ChatCommand("attack")]
        private void CmdAttack(BasePlayer player, string command, string[] args)
        {
            var pets = GetPlayerPets(player);
            if (pets.Count > 0)
            {
                var target = GetLookEntity(player, 50f);
                if (target != null && target != player && !target.IsDead())
                {
                    foreach (var pet in pets)
                    {
                        if (target == pet.Entity) continue; 
                        
                        pet.SetCommand(PetCommand.Attack, target, 10f);
                    }
                    player.ChatMessage($"Commanded {pets.Count} wolf(s) to attack {target.ShortPrefabName} for 10 seconds!");
                }
                else player.ChatMessage("Invalid attack target. Make sure you are looking directly at an entity.");
            }
            else player.ChatMessage("You don't have any pet wolves.");
        }

        #endregion

        #region Custom AI States

        public class State_Follow : FSMStateBase
        {
            private BaseEntity _entity;
            private LimitedTurnNavAgent _navAgent;

            public float StopDistance = 3f;
            public float SprintDistance = 15f;
            public float RunDistance = 8f;

            public State_Follow(BaseEntity entity, LimitedTurnNavAgent navAgent)
            {
                Name = "Follow Owner";
                _entity = entity;
                _navAgent = navAgent;
            }

            public override EFSMStateStatus OnStateUpdate(float deltaTime)
            {
                if (_navAgent == null || _entity == null) return EFSMStateStatus.None;

                if (!_entity.TryGetComponent<PetWolfComponent>(out var data) || data.Owner == null || data.Owner.IsDead())
                {
                    return EFSMStateStatus.Failure; 
                }

                float distance = Vector3.Distance(_entity.transform.position, data.Owner.transform.position);

                if (distance > StopDistance)
                {
                    _navAgent.SetDestination(data.Owner.transform.position, true);
                    if (distance >= SprintDistance) _navAgent.SetSpeed(LimitedTurnNavAgent.Speeds.Sprint);
                    else if (distance >= RunDistance) _navAgent.SetSpeed(LimitedTurnNavAgent.Speeds.Run);
                    else _navAgent.SetSpeed(LimitedTurnNavAgent.Speeds.Walk);
                }
                else
                {
                    if (_navAgent.IsFollowingPath) _navAgent.ResetPath();
                }

                return EFSMStateStatus.None;
            }
        }

        public class State_Stay : FSMStateBase
        {
            private LimitedTurnNavAgent _navAgent;

            public State_Stay(LimitedTurnNavAgent navAgent)
            {
                Name = "Stay Still";
                _navAgent = navAgent;
            }

            public override EFSMStateStatus OnStateUpdate(float deltaTime)
            {
                if (_navAgent != null && _navAgent.IsFollowingPath)
                {
                    _navAgent.ResetPath();
                }
                return EFSMStateStatus.None;
            }
        }

        #endregion

        #region Harmony Patches

        [HarmonyPatch(typeof(Wolf2FSM), "SetState")]
        public class Wolf2FSM_SetState_Patch
        {
            public static bool Prefix(Wolf2FSM __instance, FSMStateBase newState)
            {
                if (__instance.baseEntity != null && __instance.baseEntity.TryGetComponent<PetWolfComponent>(out var pet))
                {
                    if (newState == __instance.dead)
                        return true;

                    if (pet.Command == PetCommand.Attack)
                        return true;

                    if (pet.Command == PetCommand.Follow && newState == pet.FollowState) return true;
                    if (pet.Command == PetCommand.Stay && newState == pet.StayState) return true;
                    if (pet.Command == PetCommand.Sleep && newState == __instance.sleep) return true;
                    if (pet.Command == PetCommand.Intimidated && newState == __instance.intimidated) return true;

                    return false; // Block unauthorized transitions
                }
                return true;
            }
        }

        [HarmonyPatch(typeof(SenseComponent), "FindTarget")]
        public class SenseComponent_FindTarget_Patch
        {
            public static bool Prefix(SenseComponent __instance, ref BaseEntity target, ref bool __result)
            {
                if (__instance.baseEntity != null && __instance.baseEntity.TryGetComponent<PetWolfComponent>(out var pet))
                {
                    if (pet.Command == PetCommand.Attack && pet.AttackTarget != null && !pet.AttackTarget.IsDead())
                    {
                        target = pet.AttackTarget;
                        __result = true;
                        return false; 
                    }
                    
                    target = null;
                    __result = false;
                    return false; 
                }
                return true;
            }
        }

        [HarmonyPatch(typeof(State_Attack), "OnStateEnter")]
        public class State_Attack_OnStateEnter_Patch
        {
            public static bool Prefix(State_Attack __instance, FSMPayload payload, ref EFSMStateStatus __result)
            {
                if (__instance != null && __instance.Owner != null)
                {
                    if (__instance.Owner.TryGetComponent<PetWolfComponent>(out var pet))
                    {
                        if (pet.Command != PetCommand.Attack)
                        {
                            __result = EFSMStateStatus.Failure;
                            return false; 
                        }
                    }
                }
                return true;
            }
        }

        // PREVENT DEAD BODY EATING: Stops the wolf from approaching food
        [HarmonyPatch(typeof(State_ApproachFood), "OnStateEnter")]
        public class State_ApproachFood_OnStateEnter_Patch
        {
            public static bool Prefix(State_ApproachFood __instance, FSMPayload payload, ref EFSMStateStatus __result)
            {
                if (__instance != null && __instance.Owner != null && __instance.Owner.TryGetComponent<PetWolfComponent>(out _))
                {
                    __result = EFSMStateStatus.Failure;
                    return false; 
                }
                return true;
            }
        }

        // PREVENT DEAD BODY EATING: Stops the physical eating state
        [HarmonyPatch(typeof(State_EatFood), "OnStateEnter")]
        public class State_EatFood_OnStateEnter_Patch
        {
            public static bool Prefix(State_EatFood __instance, FSMPayload payload, ref EFSMStateStatus __result)
            {
                if (__instance != null && __instance.Owner != null && __instance.Owner.TryGetComponent<PetWolfComponent>(out _))
                {
                    __result = EFSMStateStatus.Failure;
                    return false; 
                }
                return true;
            }
        }

        [HarmonyPatch(typeof(Wolf2FSM), "Hurt")]
        public class Wolf2FSM_Hurt_Patch
        {
            public static bool Prefix(Wolf2FSM __instance, HitInfo hitInfo)
            {
                if (__instance.baseEntity != null)
                {
                    return !__instance.baseEntity.TryGetComponent<PetWolfComponent>(out _);
                }
                return true;
            }
        }

        [HarmonyPatch(typeof(Wolf2FSM), "Intimidate")]
        public class Wolf2FSM_Intimidate_Patch
        {
            public static bool Prefix(Wolf2FSM __instance, BaseEntity target)
            {
                if (__instance.baseEntity != null)
                {
                    return !__instance.baseEntity.TryGetComponent<PetWolfComponent>(out _);
                }
                return true;
            }
        }

        [HarmonyPatch(typeof(Wolf2FSM), "OnDied")]
        public class Wolf2FSM_OnDied_Patch
        {
            public static void Postfix(Wolf2FSM __instance, HitInfo hitInfo)
            {
                if (__instance.baseEntity != null && __instance.baseEntity.TryGetComponent<PetWolfComponent>(out var pet))
                {
                    UnityEngine.Object.Destroy(pet);
                }
            }
        }

        #endregion
    }
}
