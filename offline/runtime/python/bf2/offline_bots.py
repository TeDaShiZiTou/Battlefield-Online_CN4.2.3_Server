"""Private engine script. Compatible with the shipped Python 2 interpreter.

Only local PvP rooms enable this controller. Training retains its own bots.

The shipped BFO.EmbeddedPython build has no ``nt`` module, so ``import os``
raises "no os specific module found" and kills ``bf2.init_module`` before this
module can register anything. Keep to builtins + ``time`` + ``random`` and
derive every path from ``__file__`` with string operations.
"""
import time
import random

# Embedded Windows CPython 2.3 has time.clock; current test runners do not.
_clock = getattr(time, 'clock', time.time)

MAX_MAP_PLAYERS = 100
MAX_SQUAD_MEMBERS = 8
KIT_SLICE_MAX = 4
KIT_SLICE_SECONDS = 0.0015
KIT_SLICE_INTERVAL = 0.016
# This release ships the four original front-line kits. Assault, Specops and
# Support collapse into Medic inside Kit::setKitType, so assigning them would
# only ever produce more medics.
BOT_CLASSES = ('Medic', 'Engineer', 'AT', 'Sniper')
KIT_TYPES = (1, 2, 3, 4)
# All three shipped kit families exist for every class. Reuse their complete
# native loadouts (including class tools), not guessed item IDs or mutations
# of shared templates. Soldier allegiance/costume still uses the actual team.
KIT_FAMILIES = ('US', 'MEC', 'CH')
ROOM_MODES = ('gpm_cq', 'gpm_cq1', 'gpm_tdm', 'gpm_esc', 'gpm_ab',
              'gpm_ttd', 'gpm_tnk', 'gpm_sql', 'gpm_nmt')


def first_int(value):
    """Normalise an engine value to a plain int, or None.

    Several player getters return a wrapped sequence rather than a bare number
    on this build, and the embedded Python 2.3 runtime gives tuples no
    ``index()`` method, so any sequence is unwrapped to its first element.
    """
    if type(value) in (tuple, list):
        if not value:
            return None
        value = value[0]
    try:
        return int(value)
    except (TypeError, ValueError):
        return None


def _separator(path):
    # Python 2.3 has no conditional expressions; keep this branch explicit.
    if '\\' in str(path):
        return '\\'
    return '/'


def _split(path, sep):
    """Split on ``sep`` after folding the other Windows separator into it.

    ``__file__`` is mixed in practice: the package path keeps the forward
    slashes that came from ``sys.path`` while the importer appends its own
    backslash, so ``str.split(sep)`` would return the whole path as one part.
    """
    text = str(path)
    if sep == '\\':
        text = text.replace('/', '\\')
    else:
        text = text.replace('\\', '/')
    parts = []
    for part in text.split(sep):
        if part not in ('', '.'):
            parts.append(part)
    return parts


def offline_root():
    """<game>/offline, derived from the imported bytecode path."""
    path = str(__file__)
    sep = _separator(path)
    parts = _split(path, sep)
    if parts:
        parts = parts[:-1]                      # the module file itself
    # .../offline/runtime/python/bf2/offline_bots.pyc -> .../offline
    for name in ('bf2', 'python', 'runtime'):
        if parts and parts[-1].lower() == name:
            parts = parts[:-1]
    root = sep.join(parts)
    if not root:
        return '..'
    return root


def evidence_file(name):
    sep = _separator(offline_root())
    return offline_root() + sep + 'evidence' + sep + name


def sibling_file(path, name):
    """Directory of ``path`` plus ``name``, built without the os module."""
    sep = _separator(path)
    parts = _split(path, sep)
    if len(parts) < 2:
        return name
    head = sep.join(parts[:-1])
    if not head:
        return name
    return head + sep + name


def additions(players, capacity):
    """Count humans as occupied slots; return team deficits for one human."""
    humans = 0
    counts = [0, 0, 0]
    for team, is_ai in players:
        if not is_ai:
            humans += 1
            if team not in (1, 2):
                return (0, 0)
        if team in (1, 2):
            counts[team] += 1
    if humans != 1:
        return (0, 0)
    # The field is byte-sized on the wire; the supported in-map total is
    # 100 participants, including the human and all BOTs.
    capacity = min(MAX_MAP_PLAYERS, max(1, int(capacity)))
    if capacity == 1:
        return (0, 0)
    return (max(0, capacity // 2 - counts[1]),
            max(0, capacity - capacity // 2 - counts[2]))


def owned_team(obj):
    for getter in ('getTeam', 'cp_getParam'):
        try:
            if getter == 'getTeam':
                team = int(obj.getTeam())
            else:
                team = int(obj.cp_getParam('team'))
            if team in (1, 2):
                return team
        except (AttributeError, TypeError, ValueError, RuntimeError):
            pass
    return 0


def spawn_points(objects, control_points=(), links=None):
    result = {1: [], 2: []}
    by_id, by_name = {}, {}
    for cp in control_points:
        by_name[cp.getName()] = cp
        try:
            by_id[int(cp.cp_getParam('id'))] = cp
        except (AttributeError, TypeError, ValueError, RuntimeError):
            pass
    if links is None:
        links = {}
    for obj in objects:
        team = 0
        parent = obj
        for depth in range(5):
            if parent is None:
                break
            team = owned_team(parent)
            if team in (1, 2):
                break
            try:
                parent = parent.getParent()
            except (AttributeError, RuntimeError):
                break
        if team not in (1, 2):
            # TDM/NMT spawns are independent root objects, NOT children of
            # their control point. Resolve the explicit controlPointId link.
            cp = None
            try:
                cp = by_id.get(int(obj.getTemplateProperty('controlPointId')))
            except (AttributeError, TypeError, ValueError, RuntimeError):
                pass
            if cp is None:
                cp = by_name.get(links.get(obj.getName()))
            if cp is not None:
                team = owned_team(cp)
        if team in (1, 2):
            result[team].append(obj.getName())
    return result


class Controller:
    def __init__(self, host, bf2, config, spawn_links=None):
        self.host, self.bf2, self.config = host, bf2, config
        self.spawn_links = spawn_links or {}
        self.status = None
        self.timer = None
        self.pending = []
        self.round_key = None
        self.last_message = None
        self.classes = {}
        self.next_class = {1: 0, 2: 0}
        self.class_bags = {1: [], 2: []}
        self.loadouts = {}
        self.equipment_bags = {}
        self.ticket_key = None
        self.faction_probe = None
        self.last_roster_state = None
        self.cached_spawns_key = None
        self.cached_spawns = None
        self.cached_spawns_time = 0.0
        self.squad_attempts = {}
        self.spawn_config = None
        self.assignment_count = 0
        self.repair_count = 0
        self.kit_seconds = 0.0
        self.peak_kit_seconds = 0.0
        self.log_full = False
        self.action_log_full = False
        self.deck_checked = False
        self.planned = False
        # Native registerHandler deduplicates by PyObject pointer identity.
        self.spawn_handler = self.on_spawn
        self.kit_work = []
        self.kit_waiting = {}
        self.kit_timer = None
        self.kit_window = None
        self.kit_inline = 0
        self.kit_deferred = 0
        self.kit_batches = 0
        self.kit_batch_peak = 0.0
        self.kit_stale = 0
        self.kit_unarmed = 0
        self.kit_fallback = 0
        self.review_due = {}
        self.review_group = 0
        self.reused_kits = 0
        self.order_pending = {}
        self.order_timers = {}
        self.order_sent = {}
        self.order_voice = {}
        self.issuing_order = False
        self.support_counts = [0, 0, 0]
        self.support_dirty = False
        self.support_bound = False
        self.support_events = (('PlayerRevived', self.on_revived),
                               ('PlayerRepairPoint', self.on_repaired),
                               ('PlayerKilled', self.on_kill),
                               ('SquadOrder', self.on_order))

    # Observe completed native actions only. No per-shot / per-frame callback,
    # no forced spawning, and no changes to kills, scores or ammunition.
    def record_support(self, player, index):
        try:
            if (self.status == self.bf2.GameStatus.Playing and self.round_key
                    and player is not None and player.isAIPlayer()
                    and (player.index, player.getTeam()) in self.classes):
                self.support_counts[index] += 1
                self.support_dirty = True
        except Exception:
            pass

    def on_revived(self, victim, actor):
        self.record_support(actor, 0)

    def on_repaired(self, actor, vehicle):
        self.record_support(actor, 1)

    def on_kill(self, victim, actor, weapon, assists, obj, slot):
        try:
            if weapon is not None and weapon.templateName.lower() in ('at_mine', 'at_mine_projectile'):
                self.record_support(actor, 2)
        except Exception:
            pass

    # SquadOrder(team,squad,pos,type,source) from gpm_pve_sql_easy.
    # source is an input method, not a player index. Let native orders settle
    # before repairing missed delivery. Do not store native player handles.
    def on_order(self, team, squad, pos, kind, source):
        try:
            if self.issuing_order or self.status != self.bf2.GameStatus.Playing:
                return
            team, squad, kind = first_int(team), first_int(squad), first_int(kind)
            if team not in (1, 2) or not squad or squad < 1 or not self.round_key:
                return
            key = (team, squad)
            if kind == 0:
                self.order_pending.pop(key, None)
                self.order_sent.pop(key, None)
                return
            if kind not in (4, 5, 6, 7, 8, 9) or len(pos) != 3:
                return
            dest = tuple([float(x) for x in pos])
            for x in dest:
                if not -1000000.0 < x < 1000000.0:
                    return
            leader = self.bf2.playerManager.getSquadLeader(team, squad)
            if leader is None or leader.isAIPlayer():
                return
            now = self.host.timer_getWallTime()
            token = (leader.index, kind, dest)
            last = self.order_sent.get(key)
            if last and last[0] == token and 0 <= now - last[1] < 2.0:
                return
            self.order_sent[key] = (token, now)
            self.order_pending[key] = (self.round_key, token)
            if key not in self.order_timers:
                self.order_timers[key] = self.bf2.Timer(self.deliver_order, 0.25, 0, (key, self.order_pending))
        except Exception:
            import sys
            self.log('squad event failed: ' + str(sys.exc_info()[1]))

    def deliver_order(self, data):
        try:
            key, pending = data
            if pending is not self.order_pending:
                return
            timer = self.order_timers.pop(key, None)
            if timer is not None:
                timer.destroy()
            if key not in pending:
                return
            generation, token = pending.pop(key)
            human, kind, dest = token
            team, squad = key
            if self.status != self.bf2.GameStatus.Playing or generation != self.round_key:
                return
            config = self.read_config()
            if (config.get('enabled') != '1' or config.get('round') != generation
                    or self.bf2.serverSettings.getGameMode() not in ROOM_MODES):
                return
            pm = self.bf2.playerManager
            lead = pm.getSquadLeader(team, squad)
            if (not lead or lead.index != human or lead.isAIPlayer()
                    or first_int(lead.getTeam()) != team or first_int(lead.getSquadId()) != squad):
                return
            required = {7: 2, 9: 3}.get(kind)
            bots, ready = [], []
            for bot in pm.getPlayersInSquad(team, squad):
                if (not bot or not bot.isAIPlayer() or not bot.isAlive()
                        or first_int(bot.getTeam()) != team or first_int(bot.getSquadId()) != squad):
                    continue
                bots.append(bot)
                if not required or first_int(bot.getKitType()) == required:
                    ready.append(bot)
            if not bots:
                return
            response = 'AIRMNegative'
            speaker = bots[0]
            if ready:
                speaker = ready[0]
                accepted = True
                for bot in ready:
                    try:
                        if not first_int(bot.getIfAcceptedOrder()):
                            accepted = False
                            break
                        current = bot.getOrderPosition()
                        if sum([(current[i]-dest[i])**2 for i in range(3)]) > 4.0:
                            accepted = False
                            break
                    except Exception:
                        accepted = False
                        break
                if not accepted:
                    self.issuing_order = True
                    try:
                        result = self.bf2.gameLogic.issueSquadOrder(team, squad, dest, kind)
                        accepted = result is None or bool(result)
                    finally:
                        self.issuing_order = False
                if accepted:
                    response = 'AIRMRoger'
            now = self.host.timer_getWallTime()
            previous = self.order_voice.get(key)
            if previous is None or not 0 <= now - previous < 2.0:
                self.order_voice[key] = now
                self.bf2.gameLogic.enqueRadioMessage(speaker.index, response, 'AIRCSquad')
                self.log('squad order team=%d squad=%d type=%d bot=%d reply=%s' % (
                    team, squad, kind, speaker.index, response))
        except Exception:
            import sys
            self.log('squad dispatch failed: ' + str(sys.exc_info()[1]))
    def reset_classes(self):
        self.cancel_kit_work()
        for timer in self.order_timers.values():
            try:
                timer.destroy()
            except Exception:
                pass
        self.order_timers = {}
        self.review_group = 0
        self.review_due = {}
        self.reused_kits = 0
        self.order_pending = {}
        self.order_sent = {}
        self.order_voice = {}
        self.support_counts = [0, 0, 0]
        self.support_dirty = False
        self.deck_checked = False
        self.planned = False
        self.classes = {}
        self.next_class = {1: 0, 2: 0}
        self.class_bags = {1: [], 2: []}
        self.loadouts = {}
        self.equipment_bags = {}
        self.last_roster_state = None
        self.cached_spawns_key = None
        self.cached_spawns = None
        self.cached_spawns_time = 0.0
        self.squad_attempts = {}

    def accept_decks(self, config):
        # First assignment of this generation only. No waiting for the server,
        # no second config file and no cross-round player references.
        self.deck_checked = True
        if (first_int(config.get('capacity')) or 0) < 64:
            return
        packs = {}
        for team in (1, 2):
            deck = config.get('deck%d' % team, '')
            if len(deck) != 52:
                return
            for offset in range(0, 52, 4):
                block = deck[offset:offset+4]
                if not ('0' in block and '1' in block and '2' in block and '3' in block):
                    return
            packs[team] = [int(ch) for ch in deck]
            packs[team].reverse()
        self.class_bags = packs
        self.planned = True

    def prefer_existing(self, player, team, prefix):
        # Only consume an unused card in the CURRENT group of four. Match the
        # full native template, not just a class number; never borrow a kit.
        bag = self.class_bags[team]
        if not bag or not self.planned:
            return None
        try:
            current = player.getKit()
            if current is None:
                return None
            actual = first_int(player.getKitType())
            if actual not in KIT_TYPES:
                return None
            selected = actual - 1
            if current.templateName.lower() != (prefix+'_'+BOT_CLASSES[selected]).lower():
                return None
            if not player.getPrimaryWeapon():
                return None
            start = ((len(bag)-1) // 4) * 4
            for i in range(len(bag)-1, start-1, -1):
                if bag[i] == selected:
                    return bag.pop(i)
        except Exception:
            pass
        return None

    def choose_class(self, team):
        # An independently shuffled bag per side: every supported class is
        # represented before repeats, without a predictable sequence.
        bag = self.class_bags[team]
        if not bag:
            bag.extend(range(len(BOT_CLASSES)))
            random.shuffle(bag)
        return bag.pop()

    def choose_equipment(self, team, selected):
        key = (team, selected)
        bag = self.equipment_bags.get(key)
        if not bag:
            bag = list(KIT_FAMILIES)
            random.shuffle(bag)
            self.equipment_bags[key] = bag
        return bag.pop()

    def return_reservations(self, reserved_class, reserved_equipment):
        if reserved_class is not None:
            self.class_bags[reserved_class[0]].append(reserved_class[1])
        if reserved_equipment is not None:
            self.equipment_bags[reserved_equipment[0]].append(reserved_equipment[1])

    def cancel_kit_work(self):
        timer = self.kit_timer
        self.kit_timer = None
        self.kit_window = None
        self.kit_inline = 0
        self.kit_work = []
        self.kit_waiting = {}
        if timer is not None:
            try:
                timer.destroy()
            except Exception:
                pass

    def arm_kit_timer(self):
        if self.kit_timer is None:
            # The work list also serves as a generation token for late timers.
            self.kit_timer = self.bf2.Timer(self.drain_kits, KIT_SLICE_INTERVAL, 0, self.kit_work)

    def queue_kit(self, player, team):
        # Keep ordinary spawns synchronous. Only defer the extra class change,
        # never soldier creation. Unarmed actors must get a usable kit now.
        key = (player.index, team)
        try:
            now = self.host.timer_getWallTime()
            if self.kit_window is None or not 0 <= now - self.kit_window < KIT_SLICE_INTERVAL:
                self.kit_window, self.kit_inline = now, 0
            if not self.kit_work and self.kit_inline < 2:
                self.kit_inline += 1
                return False
            if not hasattr(self.bf2.playerManager, 'getPlayerByIndex'):
                self.kit_fallback += 1
                return False
            if not player.getPrimaryWeapon():
                self.kit_waiting.pop(key, None)
                self.kit_unarmed += 1
                return False
            profile = player.getProfileId()
            if key not in self.kit_waiting:
                if len(self.kit_work) >= MAX_MAP_PLAYERS:
                    self.kit_fallback += 1
                    return False
                self.arm_kit_timer()
                self.kit_work.append(key)
                self.kit_deferred += 1
            self.kit_waiting[key] = profile
            return True
        except Exception:
            self.kit_waiting.pop(key, None)
            self.kit_fallback += 1
            return False

    def drain_kits(self, work):
        if work is not self.kit_work:
            return
        timer = self.kit_timer
        self.kit_timer = None
        start = _clock()
        try:
            if timer is not None:
                timer.destroy()
            config = self.read_spawn_config()
            if (self.status not in (self.bf2.GameStatus.Playing, self.bf2.GameStatus.PreGame,
                                    self.bf2.GameStatus.StartCountDown)
                    or config.get('enabled') != '1' or config.get('round') != self.round_key
                    or self.bf2.serverSettings.getGameMode() not in ROOM_MODES):
                self.cancel_kit_work()
                return
            for i in range(KIT_SLICE_MAX):
                if not work or work is not self.kit_work or (i and _clock()-start >= KIT_SLICE_SECONDS):
                    break
                key = work.pop(0)
                if key not in self.kit_waiting:
                    continue
                profile = self.kit_waiting.pop(key)
                try:
                    p = self.bf2.playerManager.getPlayerByIndex(key[0])
                    if (p is None or not p.isAIPlayer() or p.getTeam() != key[1]
                            or p.getProfileId() != profile or not p.isAlive() or p.isManDown()):
                        self.kit_stale += 1
                        continue
                    soldier = p.getDefaultVehicle()
                    if soldier is None or p.getVehicle() != soldier:
                        self.kit_stale += 1
                        continue
                    self.on_spawn(p, soldier, config)
                except Exception:
                    self.kit_stale += 1
            if work and work is self.kit_work:
                self.arm_kit_timer()
            self.kit_batches += 1
            self.kit_batch_peak = max(self.kit_batch_peak, _clock()-start)
        except Exception:
            # The regular reconciliation pass repairs anything still missing.
            self.cancel_kit_work()
            self.log('spawn budget interrupted; normal kit audit active')

    def matches_kit(self, player, name, selected):
        try:
            current = player.getKit()
            return (current is not None and current.templateName.lower() == name.lower()
                    and first_int(player.getKitType()) == KIT_TYPES[selected]
                    and bool(player.getPrimaryWeapon()))
        except Exception:
            return False

    def on_spawn(self, player, vehicle, config=None):
        # Same engine-thread API as the original tutorials and gpm_sql.
        # Never replace a human's warehouse equipment or spawn extra players.
        reserved_class = None
        reserved_equipment = None
        committed = False
        try:
            if not player.isAIPlayer():
                return
            if self.status not in (
                    self.bf2.GameStatus.Playing, self.bf2.GameStatus.PreGame,
                    self.bf2.GameStatus.StartCountDown):
                return
            native_spawn = config is None
            if native_spawn:
                config = self.read_spawn_config()
            if config.get('enabled') != '1' or self.bf2.serverSettings.getGameMode() not in ROOM_MODES:
                return
            generation = config.get('round', '')
            if not generation:
                return
            if self.round_key != generation:
                self.flush_assignments()
                self.round_key = generation
                self.pending = []
                self.reset_classes()
            team = player.getTeam()
            if team not in (1, 2):
                return
            key = (player.index, team)
            sliced = native_spawn and (first_int(config.get('capacity')) or 0) >= 64
            selected = self.classes.get(key)
            if sliced and selected is None and self.queue_kit(player, team):
                return
            faction = self.bf2.gameLogic.getTeamName(team).upper()
            if self.faction_probe is None:
                self.faction_probe = 1
                try:
                    self.log('factions: [0]=%s [1]=%s [2]=%s team=%d -> %s' % (
                        self.bf2.gameLogic.getTeamName(0),
                        self.bf2.gameLogic.getTeamName(1),
                        self.bf2.gameLogic.getTeamName(2), team, faction))
                except Exception:
                    pass
            prefix = {'US': 'US', 'USA': 'US', 'MEC': 'MEC', 'RUS': 'MEC',
                      'RU': 'MEC', 'CH': 'CH', 'CHINA': 'CH'}.get(faction)
            if prefix is None:
                self.log('no verified BOT kits for faction %s' % faction)
                return
            if selected is None:
                if not self.deck_checked:
                    self.accept_decks(config)
                if vehicle is not None:
                    selected = self.prefer_existing(player, team, prefix)
                    if selected is not None:
                        self.classes[key] = selected
                        self.next_class[team] += 1
                        self.loadouts[key] = prefix
                        self.reused_kits += 1
                        self.review_due.pop(key, None)
                        self.kit_waiting.pop(key, None)
                        return
                selected = self.choose_class(team)
                reserved_class = (team, selected)
            family = self.loadouts.get(key)
            if family is None:
                # A kit template carries the soldier's model and uniform, so a
                # MEC soldier must never spawn a US_ kit: only the soldier's own
                # army is allowed here. Variety comes from the four classes, not
                # from borrowing another army's loadout, and there is no pool to
                # reserve from, so nothing is returned when the kit fails.
                family = prefix
            name = family + '_' + BOT_CLASSES[selected]
            # Even a first spawn can already carry the selected template.
            # A class number alone is insufficient (enemy/empty kit).
            if vehicle is not None and family == prefix and self.matches_kit(player, name, selected):
                if reserved_class is not None:
                    self.classes[key] = selected
                    self.next_class[team] += 1
                    self.loadouts[key] = family
                committed = True
                self.kit_waiting.pop(key, None)
                self.reused_kits += 1
                self.review_due.pop(key, None)
                return
            # Confirmed repeats skip the queue altogether. Only a real change
            # should take a slot, never a second pass for a newly drawn class.
            if sliced and reserved_class is None and self.queue_kit(player, team):
                return
            # In-game attribution only: include synchronous engine callbacks
            # inside spawnObject + setKit, not the whole frame or AI tick.
            started = _clock()
            try:
                kit = self.bf2.objectManager.spawnObject(name, (0.0, 0.0, 0.0))
            except Exception:
                if family == prefix:
                    raise
                # Some host builds raise for a missing template instead of
                # returning None. Both cases need the same safe fallback.
                kit = None
            if kit is None and family != prefix:
                # A map/mod may omit another army's kits. Keep the same class
                # and use its own army's verified kit; never an empty loadout.
                name = prefix + '_' + BOT_CLASSES[selected]
                kit = self.bf2.objectManager.spawnObject(name, (0.0, 0.0, 0.0))
                family = prefix
            if kit is None:
                self.return_reservations(reserved_class, reserved_equipment)
                self.log('BOT kit unavailable: ' + name)
                return
            player.setKit(kit)
            if key not in self.classes:
                self.classes[key] = selected
                self.next_class[team] += 1
            self.loadouts[key] = family
            self.review_due[key] = True
            committed = True
            self.assignment_count += 1
            elapsed = max(0.0, _clock() - started)
            self.kit_seconds += elapsed
            self.peak_kit_seconds = max(self.peak_kit_seconds, elapsed)
        except Exception:
            import sys
            if not committed:
                self.return_reservations(reserved_class, reserved_equipment)
            self.log('BOT class assignment failed: ' + str(sys.exc_info()[1]))

    def flush_assignments(self):
        if self.reused_kits:
            self.log('repeat spawn kits reused=%d round=%s' % (self.reused_kits, self.round_key))
            self.reused_kits = 0
        if self.support_dirty:
            self.log('bot_support round=%s revives=%d repair_points=%d mine_kills=%d' % (
                self.round_key, self.support_counts[0], self.support_counts[1], self.support_counts[2]))
            self.support_dirty = False
        if self.assignment_count:
            self.log('assigned kits=%d repairs=%d round=%s server_deck=%d kit_total_ms=%.2f kit_peak_ms=%.2f' % (
                self.assignment_count, self.repair_count, self.round_key, self.planned,
                self.kit_seconds * 1000.0, self.peak_kit_seconds * 1000.0))
            self.assignment_count = 0
            self.repair_count = 0
            self.kit_seconds = 0.0
            self.peak_kit_seconds = 0.0
        if self.kit_deferred or self.kit_batches or self.kit_unarmed or self.kit_fallback:
            self.log('spawn budget deferred=%d batches=%d peak_ms=%.2f pending=%d stale=%d unarmed=%d fallback=%d round=%s' % (
                self.kit_deferred, self.kit_batches, self.kit_batch_peak * 1000.0,
                len(self.kit_waiting), self.kit_stale, self.kit_unarmed, self.kit_fallback, self.round_key))
            self.kit_deferred = self.kit_batches = self.kit_stale = 0
            self.kit_unarmed = self.kit_fallback = 0
            self.kit_batch_peak = 0.0

    def log(self, message):
        if message != self.last_message:
            # Logging must never prevent handler/timer initialization.
            try:
                self.host.log('[offline-bots] ' + message)
            except Exception:
                pass
            self.last_message = message
            # Release engines may discard host.log. Keep bounded local evidence.
            spill = self.log_full
            filename = 'local-room-bots.log'
            if spill:
                if self.action_log_full or not (message.startswith('squad ') or message.startswith('bot_support ')
                        or message.startswith('assigned kits=') or message.startswith('repeat spawn ')
                        or message.startswith('spawn budget ')):
                    return
                filename = 'local-room-actions.log'
            try:
                path = sibling_file(self.config, filename)
                file = open(path, 'a')
                try:
                    file.seek(0, 2)
                    if file.tell() < 1048576:
                        file.write('%d %s\n' % (time.time(), message))
                    elif spill:
                        self.action_log_full = True
                    else:
                        self.log_full = True
                finally:
                    file.close()
            except (IOError, OSError, AttributeError):
                pass

    def read_spawn_config(self):
        # Only coalesce a burst of callbacks on the engine thread. Invalidate
        # on a status change, a timer tick, either clock rewinding or a pause.
        try:
            stamp = self.host.timer_getWallTime()
        except Exception:
            stamp = None
        if type(stamp) not in (int, float):
            return self.read_config()
        now = time.time()
        if self.spawn_config is not None:
            start, wall, values = self.spawn_config
            if 0 <= stamp - start < 0.05 and 0 <= now - wall < 0.05:
                return values
        self.spawn_config = None
        values = self.read_config()
        self.spawn_config = (stamp, now, values)
        return values

    def read_config(self):
        file = open(self.config, 'r')
        try:
            # The embedded runtime is Python 2.3.4; generator expressions are
            # a 2.4 feature and prevent this entire controller from importing.
            values = dict([line.strip().split('=', 1) for line in file if '=' in line])
        finally:
            file.close()
        return values

    def ticket_limit(self):
        """Optional score cap for a short acceptance round.

        The launcher rewrites ``local-room-bots.cfg`` on every room start, so the
        cap lives in its own hot file next to that config. Applied once per
        round: re-applying every tick would pin the tickets and the round could
        never reach its end.
        """
        path = sibling_file(self.config, 'live-tickets.cfg')
        try:
            file = open(path, 'r')
        except (IOError, OSError):
            return
        value = None
        try:
            for line in file:
                if line.strip().startswith('tickets='):
                    value = line.strip().split('=', 1)[1]
        finally:
            file.close()
        if not value:
            return
        try:
            target = int(value)
        except ValueError:
            return
        if target <= 0 or self.status not in (
                self.bf2.GameStatus.PreGame, self.bf2.GameStatus.Playing,
                self.bf2.GameStatus.StartCountDown):
            return
        key = '%d@%s' % (target, self.round_key)
        if self.ticket_key == key:
            return
        self.ticket_key = key
        for team in (1, 2):
            self.bf2.gameLogic.setTickets(team, target)
        self.log('tickets=%d applied round=%s' % (target, self.round_key))

    def on_status(self, status):
        self.spawn_config = None
        self.flush_assignments()
        self.status = status
        self.log('status=%s' % status)
        if status in (self.bf2.GameStatus.EndGame, self.bf2.GameStatus.NotConnected):
            if self.support_bound:
                for name, callback in self.support_events:
                    try:
                        self.host.unregisterHandler(name, callback)
                    except Exception:
                        pass
                self.support_bound = False
            self.log_full = False
            if self.timer is not None:
                self.timer.destroy()
                self.timer = None
            self.pending = []
            self.round_key = None
            self.reset_classes()
        elif status in (self.bf2.GameStatus.PreGame, self.bf2.GameStatus.Playing,
                        self.bf2.GameStatus.StartCountDown) and self.timer is None:
            # Match the original gamemodes: refresh the handler when a world
            # becomes active, not only at the initial interpreter bootstrap.
            self.host.registerHandler('PlayerSpawn', self.spawn_handler)
            self.timer = self.bf2.Timer(self.tick, 3, 1)
            self.timer.setRecurring(3)

    def tick(self, unused=None):
        self.spawn_config = None
        config = None
        if self.status in (self.bf2.GameStatus.PreGame, self.bf2.GameStatus.Playing,
                           self.bf2.GameStatus.StartCountDown):
            try:
                config = self.read_config()
            except Exception:
                import sys
                self.log('config read failed: ' + str(sys.exc_info()[1]))
        # Local to this tick; addBot queues an event for a later update. Never
        # retain player objects between ticks or use a partial roster to fill.
        roster = None
        if config is not None and config.get('enabled') == '1':
            try:
                if self.bf2.serverSettings.getGameMode() in ROOM_MODES:
                    roster = self.player_snapshot()
                    if not self.support_bound and hasattr(self.host, 'registerHandler'):
                        self.support_bound = True
                        for name, callback in self.support_events:
                            try:
                                self.host.registerHandler(name, callback)
                            except Exception:
                                self.log('support event unavailable: ' + name)
            except Exception:
                # A disconnect can invalidate a handle. Keep independent retries.
                pass
        try:
            self.reconcile_classes(config, roster)
        except Exception:
            import sys
            self.log('class reconciliation failed: ' + str(sys.exc_info()[1]))
        try:
            self.fill(config, roster)
        except Exception:
            import sys
            self.log('fill failed: ' + str(sys.exc_info()[1]))
        try:
            self.reconcile_squad(config, roster)
        except Exception:
            import sys
            self.log('squad reconciliation failed: ' + str(sys.exc_info()[1]))
        try:
            self.ticket_limit()
        except Exception:
            import sys
            self.log('ticket limit failed: ' + str(sys.exc_info()[1]))
        self.flush_assignments()

    def player_snapshot(self):
        return [(p, p.getTeam(), p.isAIPlayer()) for p in self.bf2.playerManager.getPlayers()]

    def reconcile_classes(self, config=None, roster=None):
        # Spawn callbacks can precede Playing or a later native loadout update.
        # Verify live kits after the spawn finishes; never repeatedly replace a
        # matching kit, a dead/vehicle-only bot, a human, or a training actor.
        if self.status not in (self.bf2.GameStatus.PreGame, self.bf2.GameStatus.Playing,
                               self.bf2.GameStatus.StartCountDown):
            return
        if config is None:
            config = self.read_config()
        if config.get('enabled') != '1' or not config.get('round') or self.bf2.serverSettings.getGameMode() not in ROOM_MODES:
            return
        if roster is None:
            roster = [(p, None, None) for p in self.bf2.playerManager.getPlayers()]
        # Ignore queued work; audit assigned bots over three crowded-room ticks.
        grouped = len(roster) >= 64 and self.round_key == config['round']
        group = self.review_group
        self.review_group = (group + 1) % 3
        for player, team, ai in roster:
            try:
                if ai is None:
                    ai = player.isAIPlayer()
                if not ai:
                    continue
                if team is None:
                    team = player.getTeam()
                key = (player.index, team)
                if key in self.kit_waiting:
                    continue
                selected = self.classes.get(key)
                if grouped and selected is not None and key not in self.review_due and player.index % 3 != group:
                    continue
                if not player.isAlive():
                    continue
                actual = first_int(player.getKitType())
                self.review_due.pop(key, None)
                if self.round_key != config['round'] or selected is None or actual != KIT_TYPES[selected]:
                    before = self.assignment_count
                    if self.round_key != config['round']:
                        before = 0
                    self.on_spawn(player, None, config)
                    if self.assignment_count > before:
                        self.repair_count += 1
            except Exception:
                import sys
                self.log('BOT class verification failed: ' + str(sys.exc_info()[1]))

    def reconcile_squad(self, config=None, roster=None):
        # Put the sole human into Squad 1 first (promoted to leader by native
        # SquadAutoLeaderPatch on BFO.MainDLL.dll 0x0EE24C), then join idle
        # friendly bots up to SquadManager's native 8-member cap (0x100EF355)
        # so Q-menu tactical orders ("follow me" / AIRMFollowMe) reach them.
        if self.status != self.bf2.GameStatus.Playing:
            return
        if config is None:
            config = self.read_config()
        if config.get('enabled') != '1' or not config.get('round') or self.bf2.serverSettings.getGameMode() not in ROOM_MODES:
            return
        if self.round_key != config.get('round'):
            self.flush_assignments()
            self.pending = []
            self.reset_classes()
            self.round_key = config.get('round')
        pmgr = self.bf2.playerManager
        if not hasattr(pmgr, 'addToSquad'):
            return
        if roster is None:
            roster = self.player_snapshot()
        humans = [(p, team) for p, team, ai in roster if not ai]
        if len(humans) != 1:
            return
        human, team = humans[0]
        if not hasattr(human, 'getSquadId'):
            return
        human_team = first_int(team)
        if human_team not in (1, 2):
            return
        human_sqid = first_int(human.getSquadId())
        if human_sqid is None:
            return
        if human_sqid == 0:
            key = (human_team, human.index, 1)
            attempts = self.squad_attempts.get(key, 0)
            if attempts >= 3:
                return
            self.squad_attempts[key] = attempts + 1
            res = pmgr.addToSquad(human_team, 1, human.index)
            if res is None or res:
                self.squad_attempts[key] = 3
                self.log('added human %d team %d squad 1' % (human.index, human_team))
            else:
                self.log('engine rejected human %d team %d squad 1' % (human.index, human_team))
            return
        if human_sqid < 1:
            return
        # Never hijack another player's squad; fill Squad 1 or any squad led by the human.
        leader = None
        if hasattr(pmgr, 'getSquadLeader'):
            try:
                leader = pmgr.getSquadLeader(human_team, human_sqid)
            except Exception:
                leader = None
        if leader is not None and leader.index != human.index:
            return
        if human_sqid != 1 and (leader is None or leader.index != human.index):
            return
        in_squad = 0
        idle_bots = []
        for p, team, ai in roster:
            if first_int(team) != human_team:
                continue
            if not hasattr(p, 'getSquadId'):
                continue
            sqid = first_int(p.getSquadId())
            if sqid == human_sqid:
                in_squad += 1
                if in_squad >= MAX_SQUAD_MEMBERS:
                    return
            elif sqid == 0 and ai:
                idle_bots.append(p)
        for bot in idle_bots:
            if in_squad >= MAX_SQUAD_MEMBERS:
                break
            key = (human_team, bot.index, human_sqid)
            attempts = self.squad_attempts.get(key, 0)
            if attempts >= 3:
                continue
            self.squad_attempts[key] = attempts + 1
            res = pmgr.addToSquad(human_team, human_sqid, bot.index)
            if res is None or res:
                self.squad_attempts[key] = 3
                in_squad += 1
                self.log('added bot %d team %d squad %d' % (bot.index, human_team, human_sqid))
            else:
                self.log('engine rejected bot %d team %d squad %d' % (bot.index, human_team, human_sqid))

    def fill(self, config=None, roster=None):
        if self.status not in (self.bf2.GameStatus.PreGame, self.bf2.GameStatus.Playing,
                               self.bf2.GameStatus.StartCountDown):
            return
        if config is None:
            config = self.read_config()
        mode = self.bf2.serverSettings.getGameMode()
        if config.get('enabled') != '1' or mode not in ROOM_MODES:
            return
        if self.round_key != config.get('round'):
            self.flush_assignments()
            self.pending = []
            self.reset_classes()
            self.round_key = config.get('round')
            self.log('round=%s mode=%s capacity=%s' % (
                self.round_key, mode, config.get('capacity', '16')))
        if roster is None:
            roster = self.player_snapshot()
        cap_text = config.get('capacity', '16')
        deficits = additions([(team, ai) for p, team, ai in roster], int(cap_text))
        if deficits == (0, 0):
            state = (len(roster), cap_text)
            if self.last_roster_state != state:
                self.last_roster_state = state
                self.log('roster=%d capacity=%s waiting for a sole assigned human or already full' % state)
            return
        self.last_roster_state = None
        # ai_addBot queues an engine event. Reserve its slot until it appears
        # in the actual player roster, so a slow load never creates duplicates.
        now = time.time()
        indices = [p.index for p, team, ai in roster]
        # Slow loads can take more than 15 seconds to materialize addBot.
        # Expiring a reservation while that engine event remains queued causes
        # duplicate requests and can overfill a 100-player map. Release only
        # when its real player ID appears, or when the round is reset.
        self.pending = [(team, ident, stamp) for team, ident, stamp in self.pending
                        if ident not in indices]
        map_name = self.bf2.serverSettings.getMapName().lower()
        spawn_key = (self.round_key, map_name)
        if (self.cached_spawns_key != spawn_key
                or self.cached_spawns is None
                or not self.cached_spawns[1]
                or not self.cached_spawns[2]
                or (now - self.cached_spawns_time) >= 15.0):
            links = self.spawn_links.get(map_name, {})
            self.cached_spawns = spawn_points(self.bf2.objectManager.getObjectsOfType(
                'dice.hfe.world.ObjectTemplate.SpawnPoint'),
                self.bf2.objectManager.getObjectsOfType('dice.hfe.world.ObjectTemplate.ControlPoint'), links)
            self.cached_spawns_key = spawn_key
            self.cached_spawns_time = now
        points = self.cached_spawns
        capacity = min(MAX_MAP_PLAYERS, max(1, int(config.get('capacity', '16'))))
        for team in (1, 2):
            outstanding = len([1 for entry in self.pending if entry[1] not in indices])
            if len(roster) + outstanding >= capacity:
                break
            reserved = len([1 for entry in self.pending if entry[0] == team])
            if deficits[team-1] <= reserved:
                continue
            if not points[team]:
                self.log('waiting for team %d spawn points' % team)
                continue
            # Add at most one per side per tick to let the engine finish each
            # player initialization; use a real owned spawn, never a fake peer.
            point = points[team][(len(indices) + reserved) % len(points[team])]
            ident = self.bf2.gameLogic.addBot(team, point)
            if ident is None or int(ident) < 0:
                self.log('engine rejected team %d bot at %s' % (team, point))
                continue
            self.pending.append((team, int(ident), now))
            self.log('queued team %d bot %s at %s' % (team, ident, point))


_controller = None


def init():
    global _controller
    if _controller is not None:
        return
    # A controller fault must never abort bf2.init_module. Report it to the
    # evidence file, then let the rest of the Python bootstrap continue.
    try:
        import host
        import bf2
        import bf2.offline_spawn_links
        _controller = Controller(host, bf2, evidence_file('local-room-bots.cfg'),
                                 bf2.offline_spawn_links.LINKS)
        host.registerGameStatusHandler(_controller.on_status)
        host.registerHandler('PlayerSpawn', _controller.spawn_handler)
        _controller.log('local room controller registered classes=4 kit_types=%s' % (KIT_TYPES,))
    except Exception:
        import sys
        try:
            file = open(evidence_file('local-room-bots-error.log'), 'a')
            try:
                file.write('init failed: %s\n' % (sys.exc_info()[1],))
            finally:
                file.close()
        except Exception:
            pass
