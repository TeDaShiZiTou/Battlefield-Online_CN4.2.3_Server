"""Private engine script. Compatible with the shipped Python 2 interpreter.

Only local PvP rooms enable this controller. Training retains its own bots.

The shipped BFO.EmbeddedPython build has no ``nt`` module, so ``import os``
raises "no os specific module found" and kills ``bf2.init_module`` before this
module can register anything. Keep to builtins + ``time`` + ``random`` and
derive every path from ``__file__`` with string operations.
"""
import time
import random

MAX_MAP_PLAYERS = 100
MAX_SQUAD_MEMBERS = 8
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
        # Native registerHandler deduplicates by PyObject pointer identity.
        self.spawn_handler = self.on_spawn

    def reset_classes(self):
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
            if config is None:
                config = self.read_config()
            if config.get('enabled') != '1' or self.bf2.serverSettings.getGameMode() not in ROOM_MODES:
                return
            generation = config.get('round', '')
            if not generation:
                return
            if self.round_key != generation:
                self.round_key = generation
                self.pending = []
                self.reset_classes()
            team = player.getTeam()
            if team not in (1, 2):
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
            key = (player.index, team)
            selected = self.classes.get(key)
            if selected is None:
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
            committed = True
            self.log('assigned bot %d team %d kit %s' % (player.index, team, name))
        except Exception:
            import sys
            if not committed:
                self.return_reservations(reserved_class, reserved_equipment)
            self.log('BOT class assignment failed: ' + str(sys.exc_info()[1]))

    def log(self, message):
        if message != self.last_message:
            # Logging must never prevent handler/timer initialization.
            try:
                self.host.log('[offline-bots] ' + message)
            except Exception:
                pass
            self.last_message = message
            # Release engines may discard host.log. Keep bounded local evidence.
            try:
                path = sibling_file(self.config, 'local-room-bots.log')
                file = open(path, 'a')
                try:
                    if file.tell() < 1048576:
                        file.write('%d %s\n' % (time.time(), message))
                finally:
                    file.close()
            except (IOError, OSError, AttributeError):
                pass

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
        self.status = status
        self.log('status=%s' % status)
        if status in (self.bf2.GameStatus.EndGame, self.bf2.GameStatus.NotConnected):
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
        config = None
        if self.status in (self.bf2.GameStatus.PreGame, self.bf2.GameStatus.Playing,
                           self.bf2.GameStatus.StartCountDown):
            try:
                config = self.read_config()
            except Exception:
                import sys
                self.log('config read failed: ' + str(sys.exc_info()[1]))
        try:
            self.reconcile_classes(config)
        except Exception:
            import sys
            self.log('class reconciliation failed: ' + str(sys.exc_info()[1]))
        try:
            self.fill(config)
        except Exception:
            import sys
            self.log('fill failed: ' + str(sys.exc_info()[1]))
        try:
            self.reconcile_squad(config)
        except Exception:
            import sys
            self.log('squad reconciliation failed: ' + str(sys.exc_info()[1]))
        try:
            self.ticket_limit()
        except Exception:
            import sys
            self.log('ticket limit failed: ' + str(sys.exc_info()[1]))

    def reconcile_classes(self, config=None):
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
        for player in self.bf2.playerManager.getPlayers():
            try:
                if not player.isAIPlayer() or not player.isAlive():
                    continue
                key = (player.index, player.getTeam())
                selected = self.classes.get(key)
                actual = first_int(player.getKitType())
                if self.round_key != config['round'] or selected is None or actual != KIT_TYPES[selected]:
                    self.on_spawn(player, None, config)
                    selected = self.classes.get(key)
                    if selected is not None:
                        self.log('verified bot %s team %s requested=%d actual=%s' % (
                            player.index, player.getTeam(), KIT_TYPES[selected], actual))
            except Exception:
                import sys
                self.log('BOT class verification failed: ' + str(sys.exc_info()[1]))

    def reconcile_squad(self, config=None):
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
            self.pending = []
            self.reset_classes()
            self.round_key = config.get('round')
        pmgr = self.bf2.playerManager
        if not hasattr(pmgr, 'addToSquad'):
            return
        players = pmgr.getPlayers()
        humans = []
        for p in players:
            if not p.isAIPlayer():
                humans.append(p)
        if len(humans) != 1:
            return
        human = humans[0]
        if not hasattr(human, 'getSquadId'):
            return
        human_team = first_int(human.getTeam())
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
        for p in players:
            if first_int(p.getTeam()) != human_team:
                continue
            if not hasattr(p, 'getSquadId'):
                continue
            sqid = first_int(p.getSquadId())
            if sqid == human_sqid:
                in_squad += 1
            elif sqid == 0 and p.isAIPlayer():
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

    def fill(self, config=None):
        if self.status not in (self.bf2.GameStatus.PreGame, self.bf2.GameStatus.Playing,
                               self.bf2.GameStatus.StartCountDown):
            return
        if config is None:
            config = self.read_config()
        mode = self.bf2.serverSettings.getGameMode()
        if config.get('enabled') != '1' or mode not in ROOM_MODES:
            return
        if self.round_key != config.get('round'):
            self.pending = []
            self.reset_classes()
            self.round_key = config.get('round')
            self.log('round=%s mode=%s capacity=%s' % (
                self.round_key, mode, config.get('capacity', '16')))
        players = self.bf2.playerManager.getPlayers()
        roster = [(p.getTeam(), p.isAIPlayer()) for p in players]
        cap_text = config.get('capacity', '16')
        deficits = additions(roster, int(cap_text))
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
        indices = [p.index for p in players]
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
            if len(players) + outstanding >= capacity:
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
