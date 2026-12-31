import host
import bf2.PlayerManager
import fpformat
import bf2.stats.constants

from constants import *
from bf2 import g_debug

roundArmies = [None, None, None]

playerConnectionOrderIterator = 0
def getPlayerConnectionOrderIterator():
	global playerConnectionOrderIterator
	return playerConnectionOrderIterator

def setPlayerConnectionOrderIterator(value):
	global playerConnectionOrderIterator
	playerConnectionOrderIterator = value



sessionPlayerStatsMap = {}
def getStatsMap():
	global sessionPlayerStatsMap
	return sessionPlayerStatsMap

def setStatsMap(map):
	global sessionPlayerStatsMap
	sessionPlayerStatsMap = map



def init():
	host.registerHandler('PlayerConnect', onPlayerConnect, 1)
	host.registerHandler('PlayerDisconnect', onPlayerDisconnect, 1)
	host.registerHandler('Reset', onReset, 1)

	host.registerGameStatusHandler(onGameStatusChanged)
	
#	if host.ss_getParam('ranked'):
#		try:
#			import bf2.stats.medal_data
#		except ImportError:
#			print "Medal awarding module not found."
#		else:
#			bf2.stats.medal_data.update_rank_criteria()	

	if g_debug: print "Persistant stats module initialized."

def onGameStatusChanged(status):
	if status == bf2.GameStatus.Playing:

		# find highest player still connected
		highestPid = -1
		for pid in sessionPlayerStatsMap:
			if pid > highestPid:
				highestPid = pid
		
		global playerConnectionOrderIterator
		playerConnectionOrderIterator = highestPid + 1
		if g_debug: 
			print "Reset orderiterator to %d based on highest pid kept" % playerConnectionOrderIterator

		# Reconnect players
		if len(sessionPlayerStatsMap) == 0 or bf2.serverSettings.getGameMode() == "gpm_coop" or bf2.serverSettings.getGameMode() == "gpm_sp":
			playerConnectionOrderIterator = 0
			sessionPlayerStatsMap.clear()

			if g_debug: print "Reloading players"
			for p in bf2.playerManager.getPlayers():
				onPlayerConnect(p)
	
		global army
		roundArmies[1] = getArmy(bf2.gameLogic.getTeamName(1))
		roundArmies[2] = getArmy(bf2.gameLogic.getTeamName(2))

		# All other hooks	
		host.registerHandler('PlayerKilled', onPlayerKilled)
		host.registerHandler('PlayerDeath', onPlayerDeath)
		host.registerHandler('EnterVehicle', onEnterVehicle)
		host.registerHandler('ExitVehicle', onExitVehicle)
		host.registerHandler('PickupKit', onPickupKit)
		host.registerHandler('DropKit', onDropKit)
		host.registerHandler('PlayerChangedSquad', onPlayerChangedSquad)
		host.registerHandler('ChangedCommander', onChangedCommander)
		host.registerHandler('ChangedSquadLeader', onChangedSquadLeader)
		host.registerHandler('SquadBarFilled', onSquadBarFilled, 1)
		host.registerHandler('SquadLeaderSpawn', onSquadLeaderSpawn)
		host.registerHandler('SquadLeaderBeaconSpawn', onSquadLeaderBeaconSpawn)
		host.registerHandler('PlayerChangeWeapon', onPlayerChangeWeapon)
		host.registerHandler('PlayerBanned', onPlayerBanned)
		host.registerHandler('PlayerKicked', onPlayerKicked)
		host.registerHandler('PlayerSpawn', onPlayerSpawn)
		host.registerHandler('VehicleDestroyed', onVehicleDestroyed)
		host.registerHandler('HeadShot', onHeadShot)		

		for s in sessionPlayerStatsMap.itervalues():
			s.reset()

		for p in bf2.playerManager.getPlayers():
			p.stats.reinit(p)
			p.stats.wasHereAtStart = 1
			
		bf2.playerManager.enableScoreEvents()


	elif status == bf2.GameStatus.Ending:

		host.unregisterHandler('PlayerKilled', onPlayerKilled)
		host.unregisterHandler('PlayerDeath', onPlayerDeath)
		host.unregisterHandler('EnterVehicle', onEnterVehicle)
		host.unregisterHandler('ExitVehicle', onExitVehicle)
		host.unregisterHandler('PickupKit', onPickupKit)
		host.unregisterHandler('DropKit', onDropKit)
		host.unregisterHandler('PlayerChangedSquad', onPlayerChangedSquad)
		host.unregisterHandler('ChangedCommander', onChangedCommander)
		host.unregisterHandler('ChangedSquadLeader', onChangedSquadLeader)
		host.unregisterHandler('SquadBarFilled', onSquadBarFilled)
		host.unregisterHandler('SquadLeaderSpawn', onSquadLeaderSpawn)
		host.unregisterHandler('SquadLeaderBeaconSpawn', onSquadLeaderBeaconSpawn)
		host.unregisterHandler('PlayerChangeWeapon', onPlayerChangeWeapon)
		host.unregisterHandler('PlayerBanned', onPlayerBanned)
		host.unregisterHandler('PlayerKicked', onPlayerKicked)
		host.unregisterHandler('PlayerSpawn', onPlayerSpawn)
		host.unregisterHandler('VehicleDestroyed', onVehicleDestroyed)
		host.unregisterHandler('HeadShot', onHeadShot)
		
		# finalize stats and send snapshot
		for p in bf2.playerManager.getPlayers():
			if p.stats:
				p.stats.wasHereAtEnd = 1
				finalizePlayer(p)						
			
		# show end-of-round information
		bf2.stats.endofround.invoke()
		
		# if not ranked, clean out stats vectors
#		if not host.ss_getParam('ranked'):
		playerConnectionOrderIterator = 0
		sessionPlayerStatsMap.clear()

def onReset(data):
	for s in sessionPlayerStatsMap.itervalues():
		s.reset()

	for p in bf2.playerManager.getPlayers():
		p.stats.reinit(p)
		p.stats.wasHereAtStart = 1
	
	
	
class PlayerStat: 
	def __init__(self, player):
		self.profileId = player.getProfileId()
		self.playerId = player.index
		self.id = self.playerId
		self.connectionOrderNr = 0
		self.rank = 0
		self.roundRankup = 0
		self.dogtagCount = 0
	
		#Needs to be in here because of nonexisting medal_data on non ranked servers - updated when the global key gets updated
		self.awayBonusTimeLeft = 0
				
		self.reinit(player)
		self.reset()

	def reinit(self, player):
		self.name = player.getName()
		self.ipaddr = player.getAddress()
		self.localScore = player.score
	
	def reset(self):
		self.connectAt = date()
		self.timeOnLine = 0
		
		self.score 	= 0
		self.cmdScore 	= 0
		self.teamScore 	= 0
		self.skillScore = 0
		self.kills 	= 0
		self.teamkills 	= 0
		self.deaths 	= 0

		# vehicles
		self.vehicles = {}
		for v in range(0, NUM_VEHICLE_TYPES + 1):
			self.vehicles[v] = VehicleStat(v)
		
		for v in range(NUM_VEHICLE_ID_BEGIN, NUM_VEHICLE_ID_BEGIN + NUM_VEHICLE + 1):
			self.vehicles[v] = VehicleStat(v)
				
		# weapons
		self.weapons = {}
		# WeaponStat.enter/exit own this sparse set. Unknown type and ID
		# can remain open independently of currentWeapon(Type).
		self.activeWeapons = {}
		for w in range(0, NUM_WEAPON_TYPES + 1):
			if not w in self.weapons:
				self.weapons[w] = WeaponStat(w)
			else:
				self.weapons[w].reset()

		for w in range(NUM_WEAPON_ID_BEGIN, NUM_WEAPON_ID_BEGIN + NUM_WEAPON + 1):
			if not w in self.weapons:
				self.weapons[w] = WeaponStat(w)
			else:
				self.weapons[w].reset()
				
		self.kits = {}
		for k in range(0, NUM_KIT_TYPES + 1):
			if not k in self.kits:
				self.kits[k] = KitStat(k)
			else:			
				self.kits[k].reset()
	
		self.killedByPlayer = {}
		self.killedPlayer = {}
		self.dogTags = {}

		self.team = 0

		self.localScore.reset()
		
		#self.bulletsFired = 0
		#self.bulletsHit = 0

		self.currentKillStreak = 0
		self.currentKillStreakMedal = 0
		self.currentKillStreakMedalSecond = 0
		self.lastKillStreak = 0
		self.longestKillStreak = 0
		self.currentDeathStreak = 0
		self.longestDeathStreak = 0
		self.wasHereAtStart = 0
		self.wasHereAtEnd = 0
		self.complete = 0
		
		if g_debug: print "Resetting medals for player: " + str(self.playerId) + "(pid: " + str(self.profileId) + ")"
		self.medals = None
		
		self.spawnedTeam = 3
		self.spawnedAt = 0
		self.becameCmdAt = 0
		self.becameSqlAt = 0
		self.joinedSquadAt = 0
		self.rawTimePlayed = 0
		self.rawTimeAsCmd = 0
		self.rawTimeAsSql = 0
		self.rawTimeInSquad = 0

		self.squadLeaderBeaconSpawns = 0
		self.squadLeaderSpawns = 0
		self.squadLeaderUAV = 0
		
		self.timesBanned = 0
		self.timesKicked = 0
		self.enteredCloseToTitan = False
		self.aliveOnTitanDestruction = False
		self.titanSurvives = 0

		#Used for restricting titan weapon scoring
		self.lastTitanGunEventAt = 0
		
		self.timeAsArmy = {}
		for a in range(0, NUM_ARMIES + 1):
			self.timeAsArmy[a] = 0
			
		self.currentWeaponType = NUM_WEAPON_TYPES
		self.currentWeapon = WEAPON_ID_UNKNOWN
		self.lastWeaponType = NUM_WEAPON_TYPES
		self.lastWeapon = WEAPON_ID_UNKNOWN
		self.lastVehicleType = NUM_VEHICLE_TYPES
		self.lastVehicle = VEHICLE_ID_UNKNOWN
		self.lastKitType = NUM_KIT_TYPES


	def __getattr__(self, name):
		if name in self.__dict__: return self.__dict__[name]
		elif name == 'timePlayed':
			if self.spawnedAt:
				timeDiff = date() - self.spawnedAt
				self.rawTimePlayed += timeDiff
				if 0 <= self.spawnedTeam < len(roundArmies):
					army = roundArmies[self.spawnedTeam]
					if army in self.timeAsArmy:
						self.timeAsArmy[army] += timeDiff
				self.spawnedAt = date()
			return self.rawTimePlayed
		elif name == 'timeAsCmd':
			if self.becameCmdAt:
				self.rawTimeAsCmd += date() - self.becameCmdAt 
				self.becameCmdAt = date()
			return self.rawTimeAsCmd
		elif name == 'timeAsSql':
			if self.becameSqlAt:
				self.rawTimeAsSql += date() - self.becameSqlAt 
				self.becameSqlAt = date()
			return self.rawTimeAsSql
		elif name == 'timeInSquad':
			if self.joinedSquadAt:
				self.rawTimeInSquad += date() - self.joinedSquadAt 
				self.joinedSquadAt = date()
			return self.rawTimeInSquad
		elif name == 'lastKillStreak':
			return self.lastKillStreak
		elif name == 'awayBonusTimeLeft':
			return self.awayBonusTimeLeft
		elif name == 'army':
			if 0 <= self.spawnedTeam < len(roundArmies):
				return roundArmies[self.spawnedTeam]
			return None
		#elif name == 'accuracy':
		#	if self.bulletsFired == 0:
		#		return 0
		#	else:
		#		return 1.0 * self.bulletsHit / self.bulletsFired
		else:
			raise AttributeError, name
						
	# when same player rejoins server
	def reconnect(self, player):
		self.connectAt = date()
		self.ipaddr = player.getAddress()
		self.name = player.getName()
		self.playerId = player.index
		self.id = self.playerId
		
		bf2.playerManager.disableScoreEvents()
		
		if g_debug:
			print "Reattaching score object from old dead player %d to new player %d" % (self.localScore.index, player.index)

		player.score = self.localScore
		player.score.index = player.index

		player.score.score 	= self.score
		player.score.cmdScore 	= self.cmdScore
		player.score.rplScore 	= self.teamScore
		player.score.skillScore = self.skillScore
		player.score.kills 	= self.kills
		player.score.TKs 	= self.teamkills
		player.score.deaths 	= self.deaths

		player.score.rank	= self.rank
		
		player.stats.dogTags = self.dogTags
		player.stats.dogtagCount = self.dogtagCount
		player.stats.awayBonusTimeLeft = self.awayBonusTimeLeft	
		player.setTotalDogtagCount(self.dogtagCount)

		bf2.playerManager.enableScoreEvents()	
		
	# calculate final stats values for this player (disconnected or end of round)
	def finalize(self, player):
		self.copyPlayerData(player)
		
		if self.currentWeaponType != WEAPON_TYPE_UNKNOWN:
			self.weapons[self.currentWeaponType].exit(player)
			self.weapons[self.currentWeapon].exit(player)
			self.currentWeaponType = WEAPON_TYPE_UNKNOWN
			self.currentWeapon = WEAPON_ID_UNKNOWN

		stopSpawned(player)	
		stopInSquad(player)
		stopAsSql(player)
		stopAsCmd(player)
		
		if self.wasHereAtStart == 1 and self.wasHereAtEnd == 1:
			self.complete = 1
			
		# sum up vehicles & kits
		#collectBulletsFired(player)
		#finalizeBulletsFired(player)
			
		for v in player.stats.vehicles.itervalues():
			if v.enterAt != 0: v.exit(player)
		for v in player.stats.kits.itervalues():
			if v.enterAt != 0: v.exit(player)
		for v in player.stats.weapons.itervalues():
			if v.enterAt != 0: v.exit(player)
			#if v.pickUpAt != 0: v.drop(player)
					
	# copy data to player-stats, as player might not be awailable after this
	def copyPlayerData(self, player):
		self.timeOnLine += date() - self.connectAt

		self.localScore = player.score
		
		self.score 	= player.score.score
		self.cmdScore 	= player.score.cmdScore	
		self.teamScore 	= player.score.rplScore
		self.skillScore 	= player.score.skillScore

		self.kills 		= player.score.kills
		self.teamkills 	= player.score.TKs
		self.deaths 	= player.score.deaths

		self.rank = player.score.rank
		team = player.getTeam()
		if 0 <= team < len(roundArmies):
			self.army = roundArmies[team]
		else:
			self.army = None
		self.team = team
		
		self.dogTags = player.stats.dogTags
		self.dogtagCount = player.stats.dogtagCount
		self.awayBonusTimeLeft = player.stats.awayBonusTimeLeft
		
		if g_debug: print "Trying to copy data for player: ", self.profileId
	
#		if host.ss_getParam('ranked'):
#			if hasattr(player, 'medals'):
#				if g_debug: print "Copy medals for player: ", self.profileId
#				self.medals = player.medals
#			else:
#				if g_debug: print "Player had no medal stats. pid=", self.profileId
#		else:
		if g_debug: print "Server is not ranked - no medals will be awarded for player: ", self.profileId
			
	
class ObjectStat: 
	def __init__(self, type):
		# Dispatch once to the concrete reset, including VehicleStat fields.
		self.reset()
		self.type = type
	
	def reset(self):	
		
		# reset all non-global
		self.kills = 0
		self.killedBy = 0
		self.disabledBy = 0
		self.rawTimeInObject = 0
		#self.rawTimeInKit = 0
		self.deaths = 0
		self.score = 0
		#self.bulletsFired = 0
		#self.bulletsFiredTemp = 0
		#self.bulletsHit = 0
		#self.bulletsHitTemp = 0
		self.enterAt = 0
		#self.pickUpAt = 0
		self.enterScore = 0	
		self.headShots = 0
		
	def enter(self, player):
		self.enterAt = date()
		self.enterScore = player.score.score
	
	def exit(self, player):
		if self.enterAt == 0: return
		# Final settlement: reading timeInObject also resets enterAt to a
		# second time sample that would immediately be discarded here.
		self.rawTimeInObject += date() - self.enterAt
		self.enterAt = 0
		
		self.score += player.score.score - self.enterScore
		self.enterScore = 0 
		
	def __getattr__(self, name):
		if name in self.__dict__: return self.__dict__[name]
		elif name == 'timeInObject' or name == 'rtime':
			if self.enterAt:
				now = date()
				self.rawTimeInObject += now - self.enterAt
				self.enterAt = now
			return self.rawTimeInObject
		#elif name == 'timeInKit':
		#	if self.pickUpAt:
		#		self.rawTimeInKit += date() - self.pickUpAt
		#		self.pickUpAt = date()
		#	return self.rawTimeInKit
		#elif name == 'accuracy':
		#	if self.bulletsFired == 0:
		#		return 0
		#	else:
		#		return 1.0 * self.bulletsHit / self.bulletsFired
		else:
			raise AttributeError, name
		


class VehicleStat(ObjectStat): 
	
	def reset(self):	
		ObjectStat.reset(self)
		self.roadKills = 0
		self.destroyed = 0
		


class KitStat(ObjectStat):

	
	def enter(self, player):
		ObjectStat.enter(self, player)

		#weapons = player.getAllWeapons()
		#for w in weapons:
		#	player.stats.weapons[getWeaponType(w.templateName)].pickUp(player)
		#	player.stats.weapons[getWeaponID(w.templateName)].pickUp(player)
	
	def exit(self, player):
		ObjectStat.exit(self, player)


class WeaponStat(ObjectStat):
		
	def enter(self, player):
		if self.type < NUM_WEAPON_ID_BEGIN:
			if player.stats.currentWeaponType != WEAPON_TYPE_UNKNOWN:
				player.stats.weapons[player.stats.currentWeaponType].exit(player)
			player.stats.currentWeaponType = self.type
		else:
			if player.stats.currentWeapon != WEAPON_ID_UNKNOWN:
				player.stats.weapons[player.stats.currentWeapon].exit(player)
			player.stats.currentWeapon = self.type

		ObjectStat.enter(self, player)
		player.stats.activeWeapons[self.type] = self
	
	def exit(self,player):
		ObjectStat.exit(self, player)
		active = player.stats.activeWeapons
		if active.get(self.type) is self:
			del active[self.type]

#	def pickUp(self, player):
#		if self.pickUpAt == 0:
#			self.pickUpAt = date()		

#	def drop(self, player):
#		if self.pickUpAt == 0: return
#		time = self.timeInKit
#		self.pickUpAt = 0
		
		
	
def date():
	return host.timer_getWallTime()	
	


def finalizePlayer(player):
	if player.stats:
		player.stats.finalize(player)

def onPlayerConnect(player):

	# see if player already has a record
	player.stats = None
	connectingProfileId = player.getProfileId()
	for stats in sessionPlayerStatsMap.itervalues():
		if connectingProfileId > 0 and connectingProfileId == stats.profileId:
			if g_debug: 
				print "Found old player record, profileId ", stats.profileId
			player.stats = stats
			player.stats.reconnect(player)
	
	if not player.stats:
	
		if g_debug: 
			print "Creating new record for player profileId ", connectingProfileId
		
		# add stats record
		global playerConnectionOrderIterator
		id = playerConnectionOrderIterator
		
		newPlayerStats = PlayerStat(player)
		
		sessionPlayerStatsMap[id] = newPlayerStats
		player.stats = sessionPlayerStatsMap[id]
		
		player.stats.connectionOrderNr = playerConnectionOrderIterator
		playerConnectionOrderIterator += 1
		
	player.score.rank = player.stats.rank
	

	
def onPlayerDisconnect(player):
	finalizePlayer(player)



def onEnterVehicle(player, vehicle, freeSoldier = False):

	if player == None or vehicle == None or not getattr(player, 'stats', None): return

	vehicleType = getVehicleType(vehicle.templateName)
	vehicleID = getVehicleID(vehicle.templateName)
	
	if vehicleType == VEHICLE_TYPE_UNKNOWN:
		rootVehicle = bf2.objectManager.getRootParent(vehicle)
		if rootVehicle != None:
			vehicleType = getVehicleType(rootVehicle.templateName)
			vehicleID = getVehicleID(rootVehicle.templateName)
		else:
			rootVehicle = vehicle
	else: rootVehicle = vehicle

	if vehicleType != VEHICLE_TYPE_SOLDIER:
		# Python 2.3 values() snapshots the set; exit removes its entry.
		for w in player.stats.activeWeapons.values():
			w.exit(player)
	
	weapon = player.getPrimaryWeapon()
	if weapon:
		weaponType = getWeaponType(weapon.templateName)
		weaponID = getWeaponID(weapon.templateName)
		player.stats.weapons[weaponType].enter(player)
		player.stats.weapons[weaponID].enter(player)

	if not vehicleType in player.stats.vehicles:
		player.stats.vehicles[vehicleType] = VehicleStat(vehicleType)
		
	if not vehicleID in player.stats.vehicles:
		player.stats.vehicles[vehicleID] = VehicleStat(vehicleID)
		
	player.stats.vehicles[vehicleType].enter(player)
	player.stats.vehicles[vehicleID].enter(player)
	
	if vehicleType != VEHICLE_TYPE_UNKNOWN and vehicleID != VEHICLE_ID_UNKNOWN:
		player.stats.lastVehicleType = vehicleType
		player.stats.lastVehicle = vehicleID
		
	if weapon:
		player.stats.lastWeaponType = weaponType
		player.stats.lastWeapon = weaponID
	
	#collectBulletsFired(player)


def onExitVehicle(player, vehicle):
	
	if player == None or vehicle == None or not getattr(player, 'stats', None): return
	
	vehicleType = getVehicleType(vehicle.templateName)
	vehicleID   = getVehicleID(vehicle.templateName)
	if vehicleType == VEHICLE_TYPE_UNKNOWN:
		rootVehicle = bf2.objectManager.getRootParent(vehicle)
		if rootVehicle != None:
			vehicleType = getVehicleType(rootVehicle.templateName)
			vehicleID 	= getVehicleID(rootVehicle.templateName)
		else:
			rootVehicle = vehicle
		
		# keep track of last driver, for road kill scoring purposes
		if rootVehicle == vehicle:
			vehicle.lastDrivingPlayerIndex = player.index
		
	else: 	rootVehicle = vehicle
		
	weapon = player.getPrimaryWeapon()
	if weapon:
		weaponType = getWeaponType(weapon.templateName)
		weaponID   = getWeaponID(weapon.templateName)
		
		player.stats.weapons[weaponType].enter(player)
		player.stats.weapons[weaponID].enter(player)
	
	if vehicleType in player.stats.vehicles:
		player.stats.vehicles[vehicleType].exit(player)
	if vehicleID in player.stats.vehicles:
		player.stats.vehicles[vehicleID].exit(player)

	if weapon:
		player.stats.lastWeaponType = weaponType
		player.stats.lastWeapon = weaponID

	#collectBulletsFired(player)
	


def onPlayerSpawn(player, soldier):
	if player == None or not getattr(player, 'stats', None): return

	# One engine timestamp for state transitions belonging to this spawn.
	now = date()
	stats = player.stats
	stats.spawnedAt = now
	stats.spawnedTeam = player.getTeam()
	if player.getSquadId() != 0: stats.joinedSquadAt = now
	if player.isSquadLeader(): stats.becameSqlAt = now
	if player.isCommander(): stats.becameCmdAt = now

	onEnterVehicle(player, soldier)
	player.soldier = soldier

def onSquadLeaderSpawn(squadLeader):
	if squadLeader != None and getattr(squadLeader, 'stats', None):
		squadLeader.stats.squadLeaderSpawns += 1

def onSquadLeaderBeaconSpawn(squadLeader):
	if squadLeader != None and getattr(squadLeader, 'stats', None):
		squadLeader.stats.squadLeaderBeaconSpawns += 1
	
def onPickupKit(player, kit):
	if player == None or kit == None or not getattr(player, 'stats', None): return
	kitType = getKitType(kit.templateName)
	
	if not kitType in player.stats.kits:
		player.stats.kits[kitType] = KitStat(kitType)

	player.stats.kits[kitType].enter(player)
	player.stats.lastKitType = kitType
	
	weapon = player.getPrimaryWeapon()
	if weapon:
		player.stats.lastWeaponType = getWeaponType(weapon.templateName)
		player.stats.lastWeapon = getWeaponID(weapon.templateName)

def onDropKit(player, kit):
	if player == None or kit == None or not getattr(player, 'stats', None): return
	kitType = getKitType(kit.templateName)
	if kitType in player.stats.kits:
		player.stats.kits[kitType].exit(player)
	
	for w in player.stats.activeWeapons.values():
		w.exit(player)
		#w.drop(player)
	
	#collectBulletsFired(player)	


def onPlayerChangeWeapon(player, oldWeapon, newWeapon):
	if player == None or not getattr(player, 'stats', None): return
	
	if oldWeapon:
		oldWeaponType = getWeaponType(oldWeapon.templateName)
		oldWeaponID = getWeaponID(oldWeapon.templateName)
		player.stats.weapons[oldWeaponType].exit(player)
		player.stats.weapons[oldWeaponID].exit(player)
		
	if newWeapon:
		newWeaponType = getWeaponType(newWeapon.templateName)
		newWeaponID = getWeaponID(newWeapon.templateName)
		player.stats.weapons[newWeaponType].enter(player)
		player.stats.weapons[newWeaponID].enter(player)
		player.stats.lastWeaponType = newWeaponType
		player.stats.lastWeapon = newWeaponID

		

def onPlayerKilled(victim, attacker, weapon, assists, object, activeItemIndex):

	# check if killed by vehicle in motion
	killedByEmptyVehicle = False
	if attacker == None and weapon == None and object != None:
		if hasattr(object, 'lastDrivingPlayerIndex'):
			attacker = bf2.playerManager.getPlayerByIndex(object.lastDrivingPlayerIndex)
			killedByEmptyVehicle = True

	if victim == None or not getattr(victim, 'stats', None):
		return
		
	# killed by enemy
	if attacker != None and getattr(attacker, 'stats', None):
		
		# no kill stats for teamkills / suicides!
		if attacker.getTeam() != victim.getTeam():
	
			# streaks
			attacker.stats.currentKillStreak += 1
			attacker.stats.currentKillStreakMedal += 1
			attacker.stats.currentKillStreakMedalSecond += 1
			if g_debug: 
				print attacker.getName(), " streak = ", attacker.stats.currentKillStreakMedal, ", ", attacker.stats.currentKillStreakMedalSecond
			if attacker.stats.currentKillStreak > attacker.stats.longestKillStreak:
				attacker.stats.longestKillStreak = attacker.stats.currentKillStreak
	
			# end current death streak
			attacker.stats.currentDeathStreak = 0  

			# killedBy
			if attacker != None:
				if not victim.stats.connectionOrderNr in attacker.stats.killedPlayer:
					attacker.stats.killedPlayer[victim.stats.connectionOrderNr] = 0
				attacker.stats.killedPlayer[victim.stats.connectionOrderNr] += 1
			
				if not attacker.stats.connectionOrderNr in victim.stats.killedByPlayer:
					victim.stats.killedByPlayer[attacker.stats.connectionOrderNr] = 0
				victim.stats.killedByPlayer[attacker.stats.connectionOrderNr] += 1
					
			
			# weapon stats
			if weapon != None:
				weaponType = getWeaponType(weapon.templateName)
				weaponID   = getWeaponID(weapon.templateName)
	
				if attacker != None:
					attacker.stats.weapons[weaponType].kills += 1
					attacker.stats.weapons[weaponID].kills += 1

					#Award dogtag
					if victim != None and weaponType == WEAPON_TYPE_KNIFE:
						if not victim.stats.connectionOrderNr in attacker.stats.dogTags:
							attacker.stats.dogTags[victim.stats.connectionOrderNr] = 0
						
						attacker.stats.dogTags[victim.stats.connectionOrderNr] += 1
						bf2.gameLogic.sendGameEvent(attacker, 19, victim.index) #19 = GLDogTag
					
				if victim != None:
					victim.stats.weapons[weaponType].killedBy += 1
					victim.stats.weapons[weaponID].killedBy += 1
			
			# vehicle stats
			vehicleType = None
			vehicleID = VEHICLE_ID_UNKNOWN
			if killedByEmptyVehicle:
				vehicleType = getVehicleType(object.templateName)
				vehicleID   = getVehicleID(object.templateName)
			else:
				vehicle = attacker.getVehicle()
				if vehicle != None:
					vehicleType = getVehicleType(vehicle.templateName)
					vehicleID   = getVehicleID(vehicle.templateName)
					
					if vehicleType == VEHICLE_TYPE_UNKNOWN:
						rootVehicle = bf2.objectManager.getRootParent(vehicle)
						if rootVehicle != None:
							vehicleType = getVehicleType(rootVehicle.templateName)
							vehicleID   = getVehicleID(rootVehicle.templateName)
		
			if vehicleType != None:		
				if attacker != None:
					attacker.stats.vehicles[vehicleType].kills += 1
					attacker.stats.vehicles[vehicleID].kills += 1
				if victim != None:
					victim.stats.vehicles[vehicleType].killedBy += 1
					victim.stats.vehicles[vehicleID].killedBy += 1
	
				# road kill
				if weapon == None and object != None:
					attacker.stats.vehicles[vehicleType].roadKills += 1
					attacker.stats.vehicles[vehicleID].roadKills += 1
		
		
			# kit stats
			if attacker != None:
				kit = attacker.getKit()
				if kit != None:
					kitTemplateName = kit.templateName
					kitType = getKitType(kitTemplateName)
				else:
					kitType = attacker.stats.lastKitType
							
				if kitType in attacker.stats.kits:
					attacker.stats.kits[kitType].kills += 1
	
	# death stats are handled in onPlayerDeath.
	
	#collectBulletsFired(attacker)



def onPlayerDeath(victim):

	if g_debug: print('stats.py onPlayerDeath Start!!')
	
	#bail out if we have no victim
	if victim == None or not getattr(victim, 'stats', None):
		return

	# BFO's PlayerDeath passes (victim) only; recover the active or last vehicle safely.
	vehicle = victim.getVehicle()
	if vehicle == None:
		vehicle = getattr(victim, 'soldier', None)
	if vehicle == None:
		vehicle = victim.getDefaultVehicle()

	if vehicle != None:
		rootVehicle = bf2.objectManager.getRootParent(vehicle)
		if rootVehicle == None:
			rootVehicle = vehicle
		vehicleType = getVehicleType(rootVehicle.templateName)
		vehicleID   = getVehicleID(rootVehicle.templateName)
	else:
		vehicleType = victim.stats.lastVehicleType
		vehicleID   = victim.stats.lastVehicle
	
	stopSpawned(victim)
	stopInSquad(victim)
	stopAsSql(victim)
	stopAsCmd(victim)
		
	if getattr(victim, 'soldier', None) != None:
		onExitVehicle(victim, victim.soldier)
	#finalizeBulletsFired(victim)
	#clearBulletsFired(victim)
		
	# streaks
	victim.stats.currentDeathStreak += 1
	if victim.stats.currentDeathStreak > victim.stats.longestDeathStreak: 
		victim.stats.longestDeathStreak = victim.stats.currentDeathStreak

	# end current kill streak
	victim.stats.lastKillStreak = victim.stats.currentKillStreak
	victim.stats.currentKillStreak = 0 	
	victim.stats.currentKillStreakMedal = 0 
	victim.stats.currentKillStreakMedalSecond = 0 

	if vehicleType in victim.stats.vehicles:
		victim.stats.vehicles[vehicleType].deaths += 1
	if vehicleID in victim.stats.vehicles:
		victim.stats.vehicles[vehicleID].deaths += 1

	# kit is already dropped, so we have to get the last kit used
	if victim.stats.lastKitType in victim.stats.kits:
		victim.stats.kits[victim.stats.lastKitType].deaths += 1
		
	# weapon is already dropped, so we have to get the last weapon used
	if victim.stats.lastWeaponType in victim.stats.weapons:
		victim.stats.weapons[victim.stats.lastWeaponType].deaths += 1
	if victim.stats.lastWeapon in victim.stats.weapons:
		victim.stats.weapons[victim.stats.lastWeapon].deaths += 1
	victim.stats.enteredCloseToTitan = False
	victim.stats.aliveOnTitanDestruction = False
	victim.stats.titanSurvives = 0	
	if g_debug: print('stats.py onPlayerDeath End!!')

def onHeadShot(attacker, defender, weapon):
	# weapon stats
	if weapon != None and attacker != None and defender != None and getattr(attacker, 'stats', None):
		if attacker.getTeam() != defender.getTeam():
			weaponType = getWeaponType(weapon.templateName)
			weaponID   = getWeaponID(weapon.templateName)
			if weaponType in attacker.stats.weapons:
				attacker.stats.weapons[weaponType].headShots += 1
			if weaponID in attacker.stats.weapons:
				attacker.stats.weapons[weaponID].headShots += 1

# update accuracy on weapon, kit and vehicle
#def collectBulletsFired(player):
#	if player == None: return
#	
#	# count bullets fired
#	bulletsFired = player.score.bulletsFired
#	totBulletsFired = 0
#	kitBulletsFired = 0
#	for b in bulletsFired:
#		templateName = b[0]
#		nr = b[1]
#
#		weaponType = getWeaponType(templateName)
#		weaponID   = getWeaponID(templateName)
#		
#		player.stats.weapons[weaponType].bulletsFiredTemp = nr
#		player.stats.weapons[weaponID].bulletsFiredTemp = nr
#		totBulletsFired += nr
#
#		# only count kit stats for soldier-type weapons
#		if weaponType != WEAPON_TYPE_UNKNOWN:
#			kitBulletsFired += nr
#					
#	
#	# count bullets hit 
#	bulletsHit = player.score.bulletsGivingDamage
#	totBulletsHit = 0
#	kitBulletsHit = 0
#	for b in bulletsHit:
#		templateName = b[0]
#		nr = b[1]
#
#		weaponType = getWeaponType(templateName)
#		weaponID   = getWeaponID(templateName)
#		player.stats.weapons[weaponType].bulletsHitTemp = nr
#		player.stats.weapons[weaponID].bulletsHitTemp = nr
#		totBulletsHit += nr
#
#		# only count kit stats for soldier-type weapons
#		if weaponType != WEAPON_TYPE_UNKNOWN:
#			kitBulletsHit += nr
#	
#
#	# dont bother giving kit stats if we're in a vehicle
#	kit = player.getKit()
#	if kit != None:
#		kitType = getKitType(kit.templateName)
#		player.stats.kits[kitType].bulletsFiredTemp = kitBulletsFired
#		player.stats.kits[kitType].bulletsHitTemp = kitBulletsHit
#
#	vehicle = player.getVehicle()
#	if vehicle != None:
#		rootVehicle = bf2.objectManager.getRootParent(vehicle)
#		vehicleType = getVehicleType(rootVehicle.templateName)
#		vehicleID   = getVehicleID(rootVehicle.templateName)
#
#		player.stats.vehicles[vehicleType].bulletsFiredTemp = totBulletsFired
#		player.stats.vehicles[vehicleType].bulletsHitTemp = totBulletsHit
#
#		player.stats.vehicles[vehicleID].bulletsFiredTemp = totBulletsFired
#		player.stats.vehicles[vehicleID].bulletsHitTemp = totBulletsHit

def onVehicleDestroyed(vehicle, attacker):
	#if attacker != None and vehicle.getTeam() != 0 and vehicle.getTeam() != attacker.getTeam():
		if vehicle != None and attacker != None and getattr(attacker, 'stats', None):
			rootVehicle = bf2.objectManager.getRootParent(vehicle)
			if rootVehicle == None:
				rootVehicle = vehicle
			vehicleType = getVehicleType(rootVehicle.templateName)			
			vehicleID   = getVehicleID(rootVehicle.templateName)
			attacker.stats.vehicles[vehicleType].destroyed += 1
			attacker.stats.vehicles[vehicleID].destroyed += 1
			if g_debug: 
				print "Destroyed: ", attacker.stats.vehicles[vehicleType].destroyed, attacker.stats.vehicles[vehicleID].destroyed
		
		
#def clearBulletsFired(player):
#	bulletsFired = player.score.bulletsFiredAndClear
#	bulletsHit = player.score.bulletsGivingDamageAndClear



#def finalizeBulletsFired(player):
#	for v in player.stats.vehicles.itervalues():
#		v.bulletsFired += v.bulletsFiredTemp
#		v.bulletsHit += v.bulletsHitTemp
#		v.bulletsFiredTemp = 0
#		v.bulletsHitTemp = 0
#	for w in player.stats.weapons.itervalues():
#		w.bulletsFired += w.bulletsFiredTemp
#		w.bulletsHit += w.bulletsHitTemp
#		player.stats.bulletsFired += w.bulletsFiredTemp
#		player.stats.bulletsHit += w.bulletsHitTemp
#		w.bulletsFiredTemp = 0
#		w.bulletsHitTemp = 0
#	for k in player.stats.kits.itervalues():
#		k.bulletsFired += k.bulletsFiredTemp
#		k.bulletsHit += k.bulletsHitTemp
#		k.bulletsFiredTemp = 0
#		k.bulletsHitTemp = 0



def startSpawned(player): 
	player.stats.spawnedAt = date()
	player.stats.spawnedTeam = player.getTeam()

def startInSquad(player): player.stats.joinedSquadAt = date()
def startAsSql(player): player.stats.becameSqlAt = date()
def startAsCmd(player): player.stats.becameCmdAt = date()



def stopSpawned(player):
	if player == None:
		return

	time = player.stats.timePlayed
	player.stats.spawnedAt = 0
	player.stats.spawnedTeam = 3

def stopInSquad(player): 
	if player == None:
		return

	time = player.stats.timeInSquad
	player.stats.joinedSquadAt = 0

def stopAsSql(player): 
	if player == None:
		return

	time = player.stats.timeAsSql
	player.stats.becameSqlAt = 0

def stopAsCmd(player): 
	if player == None:
		return

	time = player.stats.timeAsCmd
	player.stats.becameCmdAt = 0
	
	
	
def onChangedCommander(team, oldCmd, newCmd):
	if newCmd and getattr(newCmd, 'stats', None) and newCmd.stats.spawnedAt != 0: startAsCmd(newCmd)
	if oldCmd and getattr(oldCmd, 'stats', None): stopAsCmd(oldCmd)


	
def onChangedSquadLeader(squad, oldSql, newSql):
	if newSql and getattr(newSql, 'stats', None) and newSql.stats.spawnedAt != 0: startAsSql(newSql)
	if oldSql and getattr(oldSql, 'stats', None): stopAsSql(oldSql)


def onSquadBarFilled(team, squadId):
	for p in bf2.playerManager.getPlayersInSquad(team, squadId):
		host.pers_plrGiveFieldUnlock(p.index)
	
def onPlayerChangedSquad(player, oldSquad, newSquad):
	if player == None or not getattr(player, 'stats', None):
		return
	if oldSquad == newSquad:
		return

	if player.stats.spawnedAt == 0:
		return
	
	if oldSquad == 0: startInSquad(player)
	if newSquad == 0: 
		stopAsSql(player)
		stopInSquad(player)
	

	
def onPlayerBanned(player, time, type):
	
	# dont count round bans
	if type == 2 or player == None or not getattr(player, 'stats', None): return 
	
	player.stats.timesBanned += 1
	


def onPlayerKicked(player):
	if player != None and getattr(player, 'stats', None):
		player.stats.timesKicked += 1
