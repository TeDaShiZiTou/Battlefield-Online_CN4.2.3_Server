import sys
import time

# coop

TAKEOVERTYPE_CAPTURE = 1
TAKEOVERTYPE_NEUTRALIZE = 2

Top = 0
Middle = 1
Bottom = 2

EID_MISSION_PROGRESS = 48
EID_PLAYER_NEEDS_REFILL = 75

MPT_CONQUER = 0
MPT_COMPLETE = 1
MPT_KILL_DEFENDER = 2

# Squad Order Enum
SONone = 0
SOMove = 4
SOAttack = 5
SODefend = 6
SORepair = 7
SODestroy = 8
SOMine = 9

import host
import bf2
import math
#from game.scoringCommon import addScore, RPL, g_scoreTable
from bf2 import g_debug

#g_scoreTable['SCORE_CAPTURE'] = 2
#g_scoreTable['SCORE_NEUTRALIZE'] = 1
#g_scoreTable['SCORE_CAPTUREASSIST'] = 1
#g_scoreTable['SCORE_NEUTRALIZEASSIST'] = 1
#g_scoreTable['SCORE_DEFEND'] = 1

g_step = 0
g_controlPoints = [] # cache, as this map won't change
g_team = 2
g_enemyTeam = 1
g_firstSpawn = 1
g_deathCount = 0
activeMissions = []
g_repairObject = None
g_allObjectSpawners = []
g_allSpawnPoints = []
g_allMissionPoints = []
g_localPlayer = None

g_rootFrame = None

g_ourForceID0 = -1
g_ourForceID1 = -1
g_ourForceID2 = -1
g_rusTankID1 = -1
g_rusTankID2 = -1
g_rusHeliID1 = -1
g_rusHeliID2 = -1
g_rusJetID = -1
g_US_APC_First_Seat = -1

g_US_APC = None
g_US_AAV = None
g_US_TANK = None

def setIndentHeader():
	global g_rootFrame

	g_rootFrame = sys._getframe(1)

def printIndent(text):
	global g_rootFrame

	depth = 0
	header = ""
	while(sys._getframe(depth) != g_rootFrame):
		header += "    "
		depth = depth + 1
	print(header + text)
	
def init():
	# events hook
	global g_step, g_controlPoints, g_team, g_enemyTeam, g_firstSpawn, g_deathCount
	global activeMissions, g_repairObject, g_allObjectSpawners, g_allSpawnPoints, g_allMissionPoints
	global g_localPlayer, g_rootFrame
	global g_ourForceID0, g_ourForceID1, g_ourForceID2
	global g_rusTankID1, g_rusTankID2, g_rusHeliID1, g_rusHeliID2, g_rusJetID, g_US_APC_First_Seat
	global g_US_APC, g_US_AAV, g_US_TANK
	g_step = 0
	g_controlPoints = []
	g_team = 2
	g_enemyTeam = 1
	g_firstSpawn = 1
	g_deathCount = 0
	activeMissions = []
	g_repairObject = None
	g_allObjectSpawners = []
	g_allSpawnPoints = []
	g_allMissionPoints = []
	g_localPlayer = None
	g_rootFrame = None
	g_ourForceID0 = -1
	g_ourForceID1 = -1
	g_ourForceID2 = -1
	g_rusTankID1 = -1
	g_rusTankID2 = -1
	g_rusHeliID1 = -1
	g_rusHeliID2 = -1
	g_rusJetID = -1
	g_US_APC_First_Seat = -1
	g_US_APC = None
	g_US_AAV = None
	g_US_TANK = None
	if g_debug: print "gpm_pve_vehicle_easy init()"
	host.registerGameStatusHandler(onGameStatusChanged)
	if host.sgl_getIsAIGame() == 1:
		host.sh_setEnableCommander(1)
	else:
		host.sh_setEnableCommander(1)
		
	host.registerHandler('TimeLimitReached', onTimeLimitReached, 1)
	host.registerHandler('VehicleSpawn', onVehicleSpawned)

	print "gpm_pve_vehicle_easy.py initialized"

def deinit():
	if g_debug: print "gpm_pve_vehicle_easy deinit()"
	bf2.triggerManager.destroyAllTriggers()
	global g_controlPoints
	g_controlPoints = []

	host.unregisterGameStatusHandler(onGameStatusChanged)
	host.unregisterHandler('VehicleSpawn', onVehicleSpawned)

	host.unregisterHandler('TimeLimitReached', onTimeLimitReached, 1)	
	host.unregisterHandler('ControlPointChangedOwner', onCPStatusChange)
	host.unregisterHandler('TicketLimitReached', onTicketLimitReached)
	host.unregisterHandler('PlayerDeath', onPlayerDeathCQ)
	host.unregisterHandler('PlayerKilled', onPlayerKilledCQ)
	host.unregisterHandler('PlayerRevived', onPlayerRevived)
	host.unregisterHandler('PlayerSpawn', onPlayerSpawn)
	host.unregisterHandler('EnterVehicle', onEnterVehicle)
	host.unregisterHandler('ExitVehicle', onExitVehicle)	
	
	host.unregisterHandler('PickupKit', onPickupKit)
	host.unregisterHandler('VehicleDestroyedWithWeapon', onVehicleDestroyedWithWeapon)
	host.unregisterHandler('VehicleFullRepaired', onVehicleFullRepaired)
	
	host.unregisterHandler('WeaponOverHeated', onWeaponOverHeated)
        host.unregisterHandler('ShowNeedRefillAmmoMessage', onShowNeedRefillAmmoMessage)
        host.unregisterHandler('ShowWeaponOverHeatMessage', onShowWeaponOverHeatMessage)

	if g_debug: print "gpm_pve_vehicle_easy.py uninitialized"

def _ensureTrainingLocalTeam():
	global g_team, g_enemyTeam, g_localPlayer
	for p in bf2.playerManager.getPlayers():
		if g_localPlayer == None or not p.isAIPlayer():
			g_localPlayer = p
			if not p.isAIPlayer():
				break
	if g_localPlayer != None and g_localPlayer.getTeam() != 2:
		g_localPlayer.setTeam(2)
	g_team = 2
	g_enemyTeam = 1

def onGameStatusChanged(status):
	global g_controlPoints
	global g_team
	global g_enemyTeam
	global g_allObjectSpawners
	global g_allSpawnPoints
	global g_allMissionPoints
	global g_localPlayer

	if g_debug: print "onGameStatusChanged - ", status
	if status == bf2.GameStatus.Playing: 
	
		# add control point triggers
		g_controlPoints = bf2.objectManager.getObjectsOfType('dice.hfe.world.ObjectTemplate.ControlPoint')
		for cp in g_controlPoints:
			radius = float(cp.getTemplateProperty('radius'))
			isHemi = int(cp.cp_getParam('isHemisphere'))
			if isHemi != 0:
				id = bf2.triggerManager.createHemiSphericalTrigger(cp, onCPTrigger, '<<PCO>>', radius, (1, 2, 3))
			else:
				id = bf2.triggerManager.createRadiusTrigger(cp, onCPTrigger, '<<PCO>>', radius, (1, 2, 3))			
			cp.triggerId = id
			cp.lastAttackingTeam = 0
			if cp.cp_getParam('team') > 0:
				cp.flagPosition = Top
			else:
				cp.flagPosition = Bottom

		_ensureTrainingLocalTeam()
			
		host.registerHandler('ControlPointChangedOwner', onCPStatusChange)
		host.registerHandler('TicketLimitReached', onTicketLimitReached)

		# player events
		host.registerHandler('PlayerDeath', onPlayerDeathCQ)
		host.registerHandler('PlayerKilled', onPlayerKilledCQ)
		host.registerHandler('PlayerRevived', onPlayerRevived)
		host.registerHandler('PlayerSpawn', onPlayerSpawn)
		host.registerHandler('EnterVehicle', onEnterVehicle)
		host.registerHandler('ExitVehicle', onExitVehicle)

		host.registerHandler('PickupKit', onPickupKit)
		host.registerHandler('VehicleDestroyedWithWeapon', onVehicleDestroyedWithWeapon)
		host.registerHandler('VehicleFullRepaired', onVehicleFullRepaired)
		
		host.registerHandler('WeaponOverHeated', onWeaponOverHeated)

                host.registerHandler('ShowNeedRefillAmmoMessage', onShowNeedRefillAmmoMessage)
                host.registerHandler('ShowWeaponOverHeatMessage', onShowWeaponOverHeatMessage)
                
		if g_debug: print "PVE_vehicle_easy gamemode initialized."

		# gather all object spawners and all spawn points
		g_allObjectSpawners = bf2.objectManager.getObjectsOfType('dice.hfe.world.ObjectTemplate.ObjectSpawner')
		for objectSpawner in g_allObjectSpawners:
			print("Object Spawner : " + objectSpawner.getName())
		g_allSpawnPoints = bf2.objectManager.getObjectsOfType('dice.hfe.world.ObjectTemplate.SpawnPoint')
		
		g_allMissionPoints = bf2.objectManager.getObjectsOfType('dice.hfe.world.ObjectTemplate.MissionPoint')
		for missionPoint in g_allMissionPoints:
			print(missionPoint.getName())

		ActiveAllSpawnPoint(False)

		setIndentHeader()
		round_mission = Round_Mission(None)
		round_mission.startMission()
		
	elif status == bf2.GameStatus.Ending:
		if g_debug: print "Ending"

	elif status == bf2.GameStatus.StartCountDown:
		#if g_debug: print "Execute( gameLogic.useTicketRule 0 )"
		#host.console_run( "gameLogic.useTicketRule 0" )
		if g_debug: print "Execute( aiSettings.setAutoSpawnBots 0 )"
		host.console_run( "aiSettings.setAutoSpawnBots 0" )
		_ensureTrainingLocalTeam()

	else:
		bf2.triggerManager.destroyAllTriggers()
		g_controlPoints = []

# calcStartTickets
def calcStartTickets(mapDefaultTickets):
	return int(mapDefaultTickets * (bf2.serverSettings.getTicketRatio() / 100.0))
	
# onTimeLimitReached
def onTimeLimitReached(value):
	global g_enemyTeam
	global g_deathCount

	if g_debug: print "Timeout.. DeathCount : ", g_deathCount
	host.sgl_setPveResult( 0, g_deathCount )
	host.sgl_endGame( g_enemyTeam, bf2.VictoryType.FINISH_PVE, 0 )

# update ticket system
def updateTicketLoss():
	areaValueTeam1 = 0
	areaValueTeam2 = 0
	totalAreaValue = 0
	numCpsTeam0 = 0
	numCpsTeam1 = 0
	numCpsTeam2 = 0
	
	# calculate control point area value for each team
	for cp in g_controlPoints:
		team = cp.cp_getParam('team')
		if team == 1:
			areaValueTeam1 += cp.cp_getParam('areaValue', team)
			totalAreaValue += areaValueTeam1
			numCpsTeam1 += 1
		elif team == 2:
			areaValueTeam2 += cp.cp_getParam('areaValue', team)
			totalAreaValue += areaValueTeam2
			numCpsTeam2 += 1
		else:
			numCpsTeam0 += 1
			totalAreaValue += 0
		
	# check if a team has no control points
	if numCpsTeam1 == 0 or numCpsTeam2 == 0:
		if numCpsTeam1 == 0:
			losingTeam = 1
			winningTeam = 2
		else:
			losingTeam = 2
			winningTeam = 1
		
		# check if there is anyone alive
		foundLivingPlayer = False
		for p in bf2.playerManager.getPlayers():
			if p.getTeam() == losingTeam and p.isAlive():
				foundLivingPlayer = True
				break
				
		if not foundLivingPlayer:

			# drop tickets
			ticketLossPerSecond = bf2.gameLogic.getDefaultTicketLossAtEndPerMin()
			bf2.gameLogic.setTicketChangePerSecond(losingTeam, -ticketLossPerSecond)
			bf2.gameLogic.setTicketChangePerSecond(winningTeam, 0)
			
			return

	
	# update ticket loss
	team1AreaOverweight = areaValueTeam1 - areaValueTeam2
	percentualOverweight = 1.0
	if totalAreaValue != 0:
		percentualOverweight = abs(team1AreaOverweight / totalAreaValue)
	
	ticketLossPerSecTeam1 = calcTicketLossForTeam(1, areaValueTeam2, -team1AreaOverweight)
	ticketLossPerSecTeam2 = calcTicketLossForTeam(2, areaValueTeam1, team1AreaOverweight)
	bf2.gameLogic.setTicketChangePerSecond(1, -ticketLossPerSecTeam1)
	bf2.gameLogic.setTicketChangePerSecond(2, -ticketLossPerSecTeam2)

# actual ticket loss calculation function
def calcTicketLossForTeam(team, otherTeamAreaValue, otherTeamAreaOverweight):
	if otherTeamAreaValue >= 100 and otherTeamAreaOverweight > 0:
		ticketLossPerSecond = (bf2.gameLogic.getDefaultTicketLossPerMin(team) / 60.0) * (otherTeamAreaOverweight / 100.0)
		return ticketLossPerSecond
	else:
		return 0
	
DOWNWARDS = -1
UPWARDS = 1	

# called when tickets reach a predetermined limit (negativ value means that the tickets have become less than the limit)
def onTicketLimitReached(team, limitId):
	if (limitId == -1):
		winner = 0
		if (team == 1):
			winner = 2
		
		elif (team == 2):
			winner = 1
		else:
			return
		
		bf2.gameLogic.setTicketState(1, 0)
		bf2.gameLogic.setTicketState(2, 0)

		host.sgl_endGame(winner, bf2.VictoryType.WIN_TICKETLIMIT_REACHED, 0)

	# update ticket state
	else:
		updateTicketWarning(team, limitId)

def onVehicleDestroyedWithWeapon( object, attacker, weapon ):
	print("onVehicleDestroyedWithWeapon : " + object.templateName)
	onMissionVehicleDestroyedWithWeapon(object, attacker, weapon)

def onVehicleSpawned( vehicle, spawner ):
	global g_repairObject
	#kyukim added
	print("onVehicleSpawned : " + vehicle.templateName + " by " + spawner.getName())

	if vehicle.templateName == 'aircontroltower':
		print("RepairObject")
		g_repairObject = vehicle
		g_repairObject.setDamage(950)
		
	if vehicle.templateName.lower().find('ustnk') != -1:
	  host.console_run( "ai.setVehicleSeatOnlyAI " + str(vehicle.getID()))
	  
	if vehicle.templateName.lower().find('apc') != -1:
	  host.console_run( "ai.setVehicleSeatOnlyAI " + str(vehicle.getID()))
	  
	if vehicle.templateName.lower().find('usaav_m6') != -1:
	  host.console_run( "ai.setVehicleSeatOnlyAI " + str(vehicle.getID()))
	
	
	onMissionVehicleSpawned(vehicle, spawner)

# called when the ticket state should be updated (for triggering messages and sounds based on tickets left)
def updateTicketWarning(team, limitId):

	oldTicketState = bf2.gameLogic.getTicketState(team)
	newTicketState = 0
	
	if (oldTicketState >= 20):
		newTicketState = 20		

	if (limitId == -2):
		newTicketState = 20
	
	elif (limitId == 2):
		newTicketState = 0		

	elif (limitId == -3):
		newTicketState += 1

	elif (limitId == -4):
		newTicketState += 2

	elif (limitId == -5):
		newTicketState += 3

	elif (limitId == -6):
		newTicketState += 4

	if (oldTicketState != newTicketState):
		bf2.gameLogic.setTicketState(team, newTicketState)
		
	
	
# called when someone enters or exits cp radius
def onCPTrigger(triggerId, cp, vehicle, enter, userData):
	global g_team
	global g_deathCount
	global g_step

	if g_debug: print "onCPTrigger ", triggerId, " ", enter

	if not cp.isValid(): return
	
	if vehicle and vehicle.getParent(): return

	if g_debug: print "CP Name ", cp.cp_getParam('name')

	# can this cp be captured at all?
	if cp.cp_getParam('unableToChangeTeam') != 0:
		return

	playersInVehicle = None	
	if vehicle:
		playersInVehicle = vehicle.getOccupyingPlayers()

	if enter and playersInVehicle:
		for p in playersInVehicle:
			tempCp = getOccupyingCP(p)
			if tempCp != None:
				if not p.getIsInsideCP():
					if g_debug: print "Resetting enterPctAt for player ", p.getName()
					p.enterCpAt = host.timer_getWallTime()
	
	if vehicle:	
		for p in playersInVehicle:
			# only count first player in a vehicle
			if p == playersInVehicle[0]:  
				if g_debug: print p.index, " is in radius. v=", vehicle.templateName
				tempCp = getOccupyingCP(p)

				if (tempCp != None and p.isAlive() and not p.isManDown()):
					p.setIsInsideCP(1)	
				else:
					p.setIsInsideCP(0)	
			else:
				p.setIsInsideCP(0)
				if enter == 1:
					bf2.gameLogic.sendHudEvent(p, 71, 49) #71 = HEEnableHelpMessage, 49 = VHMExitToCaptureFlag;


	# count people in radius
	team1Occupants = 0
	team2Occupants = 0

	pcos = bf2.triggerManager.getObjects(cp.triggerId)
	for o in pcos:
		if not o: continue # you can get None in the result tuple when the host can't figure out what object left the trigger
		if o.getParent(): continue # getOccupyingPlayers returns all players downwards in the hierarchy, so dont count them twice
		occupyingPlayers = o.getOccupyingPlayers()
		for p in occupyingPlayers:
			
			# only count first player in a vehicle
			if p != occupyingPlayers[0]: 
				continue
				
			if p.isAlive() and not p.isManDown():
				
				if not getattr(p, 'killed', False):
					if g_debug: print "Player ", p.getName(), " is inside radius"

					if p.getTeam() == 1:
						team1Occupants += 1
					elif p.getTeam() == 2:
						team2Occupants += 1

	# determine who is taking control
	team1OverWeight = team1Occupants - team2Occupants
	attackOverWeight = 0

	if team1OverWeight > 0:
		attackingTeam = 1
	elif team1OverWeight < 0:
		attackingTeam = 2
	else:
		attackingTeam = 0
	
	if team1Occupants == 0 and team2Occupants == 0:
		# nobody here, slowly go back to owning team
		if cp.cp_getParam('team') == 0:
			attackOverWeight = -0.5
		else:
			attackOverWeight = 0.5
			
		timeToChangeControl = cp.cp_getParam('timeToLoseControl')
	else:
		# raise flag if already ours, or at bottom and neutral. Otherwise lower first.
		if cp.cp_getParam('flag') == attackingTeam or (cp.flagPosition == Bottom and cp.cp_getParam('team') == 0):
			# our flag, raise
			attackOverWeight = abs(team1OverWeight)
			timeToChangeControl = cp.cp_getParam('timeToGetControl')
		else:
			# other team raised flag, lower first
			attackOverWeight = - abs(team1OverWeight)
			timeToChangeControl = cp.cp_getParam('timeToLoseControl')

	if cp.cp_getParam('onlyTakeableByTeam') != 0 and cp.cp_getParam('onlyTakeableByTeam') != attackingTeam:
		return

	# flag can only be changed when at bottom
	if cp.flagPosition == Bottom:
		cp.cp_setParam('flag', attackingTeam)

	# calculate flag raising/lowering speed
	if timeToChangeControl > 0:
		takeOverChangePerSecond = 1.0 * attackOverWeight / timeToChangeControl
	else:
		takeOverChangePerSecond = 0.0

	if (cp.flagPosition == Top and takeOverChangePerSecond > 0) or (cp.flagPosition == Bottom and takeOverChangePerSecond < 0):
		takeOverChangePerSecond = 0.0

	if abs(takeOverChangePerSecond) > 0:
		cp.flagPosition = Middle
				
	cp.cp_setParam('takeOverChangePerSecond', takeOverChangePerSecond)
	
# called when a control point flag reached top or bottom
def onCPStatusChange(cp, top):

	playerId = -1
	takeoverType = -1
	newTeam = -1
	scoringTeam = -1

	if g_debug: print "onCPStatusChange"

	if top:	cp.flagPosition = Top
	else:   cp.flagPosition = Bottom
	
	# determine capture / neutralize / defend
	if cp.cp_getParam('team') != 0:

		if top:
			# regained flag, do nothing
			pass
			
		else:
			# neutralize
			newTeam = 0
			if cp.cp_getParam('team') == 1:
				scoringTeam = 2
			else:
				scoringTeam = 1
				
			takeoverType = TAKEOVERTYPE_NEUTRALIZE

	else:

		if top:
			# capture
			newTeam = cp.cp_getParam('flag')
			scoringTeam = newTeam
			takeoverType = TAKEOVERTYPE_CAPTURE

		else:
			# hit bottom, but still neutral
			pass
	
	# scoring
	if takeoverType > 0:
		pcos = bf2.triggerManager.getObjects(cp.triggerId)
	
		# count number of players
		scoringPlayers = []
		firstPlayers = []
		for o in pcos:
			if not o: continue
			if o.getParent(): continue

			occupyingPlayers = o.getOccupyingPlayers()
			for p in occupyingPlayers:
			
				# only count first player in a vehicle
				if p != occupyingPlayers[0]: 
					continue
					
				if p.isAlive() and not p.isManDown() and p.getTeam() == scoringTeam:
					enterAt = getattr(p, 'enterCpAt', 0)
					if len(firstPlayers) == 0 or enterAt < getattr(firstPlayers[0], 'enterCpAt', 0):
						firstPlayers = [p]
					elif enterAt == getattr(firstPlayers[0], 'enterCpAt', 0):
						firstPlayers += [p]
					
					if not p in scoringPlayers:
						scoringPlayers += [p]
	
		# deal score
		for p in scoringPlayers:
			oldScore = p.score.score;
			if takeoverType == TAKEOVERTYPE_CAPTURE:
				if p in firstPlayers:
					p.score.cpCaptures += 1
					#addScore(p, 'SCORE_CAPTURE', RPL)
					bf2.gameLogic.sendGameEvent(p, 12, 0) #12 = Conquest, 0 = Capture
					playerId = p.index
				else:
					p.score.cpAssists += 1
					#addScore(p, 'SCORE_CAPTUREASSIST', RPL)
					bf2.gameLogic.sendGameEvent(p, 12, 2) #12 = Conquest, 2 = Assist


			elif takeoverType == TAKEOVERTYPE_NEUTRALIZE:
				if p in firstPlayers:
					p.score.cpNeutralizes += 1
					#addScore(p, 'SCORE_NEUTRALIZE', RPL)
					bf2.gameLogic.sendGameEvent(p, 12, 3) #12 = Conquest, 3 = Neutralize
					playerId = p.index
				else:
					p.score.cpNeutralizeAssists += 1
					#addScore(p, 'SCORE_NEUTRALIZEASSIST', RPL)
					bf2.gameLogic.sendGameEvent(p, 12, 4) #12 = Conquest, 4 = Neutralize assist
					
	# immediate ticket loss for opposite team
	enemyTicketLossInstant = cp.cp_getParam('enemyTicketLossWhenCaptured')
	if enemyTicketLossInstant > 0 and newTeam > 0:
		punishedTeam = 0
		if newTeam == 1:
			punishedTeam = 2
		elif newTeam == 2:
			punishedTeam = 1
		if punishedTeam:
			tickets = bf2.gameLogic.getTickets(punishedTeam)
			tickets -= enemyTicketLossInstant
			bf2.gameLogic.setTickets(punishedTeam, tickets)
	
	# update control point	
	cp.cp_setParam('playerId', playerId) #always set player first
	if newTeam != -1 and cp.cp_getParam('team') != newTeam:
		cp.cp_setParam('team', newTeam)
	onCPTrigger(cp.triggerId, cp, 0, 0, 0)
	updateTicketLoss()

	onMissionCPStatusChange(cp, top)
				
def onPlayerDeathCQ(victim):
	global g_deathCount

	if victim == None or not victim.isValid():
		return None	

	# punish team with one ticket
	if victim == None:
		return
	team = victim.getTeam()
	teamTickets = bf2.gameLogic.getTickets(team)
	teamTickets -= 1
	bf2.gameLogic.setTickets(team, teamTickets)

	# check if it was the last player
	foundLivingPlayer = False
	for p in bf2.playerManager.getPlayers():
		if p != victim and p.getTeam() == victim.getTeam() and p.isAlive():
			foundLivingPlayer = True

	if not foundLivingPlayer:
		updateTicketLoss()

	if victim.getTeam() == g_team:
		g_deathCount += 1
		
	onMissionPlayerDeath(victim)	

# handle onPlayerKilledCQ
def onPlayerKilledCQ(victim, attacker, weapon, assists, object, activeItemIndex):
	if not victim: 
		return
	
	victim.killed = True
	
	# update flag takeover status if victim was in a CP radius
	cp = getOccupyingCP(victim)
	if cp != None:
		onCPTrigger(-1, cp, victim.getVehicle(), False, None)

		# give defend score if killing enemy within cp radius
		if attacker != None and attacker.getTeam() != victim.getTeam()\
		   and cp.cp_getParam('unableToChangeTeam') == 0 and cp.cp_getParam('onlyTakeableByTeam') == 0:
		
			if cp != None and cp.cp_getParam('team') == attacker.getTeam():
				attacker.score.cpDefends += 1
				#addScore(attacker, 'SCORE_DEFEND', RPL)
				bf2.gameLogic.sendGameEvent(attacker, 12, 1) #12 = Conquest, 1 = Defend
	onMissionPlayerKilled(victim, attacker, weapon, assists, object, activeItemIndex)

# handle onPlayerRevived
def onPlayerRevived(victim, attacker):
	if victim == None:
		return

	# update flag takeover status if victim was in a CP radius
	victim.killed = False
	
	cp = getOccupyingCP(victim)
	if cp != None:
		onCPTrigger(-1, cp, victim.getVehicle(), True, None)
	else:	
		victim.setIsInsideCP(False)

# handle onPlayerSpawn
def onPlayerSpawn(player, vehicle):
	global g_firstSpawn
	global g_team
	global g_localPlayer

	if g_debug: print "onPlayerSpawn"
	player.killed = False
	if g_localPlayer == None and not player.isAIPlayer():
		g_localPlayer = player

	rootVehicle = bf2.objectManager.getRootParent(player.getVehicle())

	cp = getOccupyingCP(player)
	if cp != None:
		onCPTrigger(cp.triggerId, cp, rootVehicle, True, None)		
	else:	
		player.setIsInsideCP(False)

	if g_firstSpawn == 1:
		g_firstSpawn = 0
				
	onMissionPlayerSpawn(player, vehicle)

# handle onEnterVehicle
def onEnterVehicle(player, vehicle, freeSoldier = False):
	if player == None or vehicle == None:
		return

	rootVehicle = bf2.objectManager.getRootParent(vehicle)
	cp = getOccupyingCP(player)
	if cp != None:
		onCPTrigger(cp.triggerId, cp, rootVehicle, True, None)		
	else:	
		player.setIsInsideCP(False)
		
	onMissionEnterVehicle(player, vehicle)

# handle onExitVehicle
def onExitVehicle(player, vehicle):

	if g_debug: print "onExitVehicle"
	if vehicle == None:
		return
	#Player remaining in vehicle might capture CP
	playersInVehicle = vehicle.getOccupyingPlayers()
	if len(playersInVehicle) != 0:
		remainingPlayer = playersInVehicle[0]
		if remainingPlayer != None:
			cpRm = getOccupyingCP(remainingPlayer)
			if cpRm != None and remainingPlayer.getVehicle() != None:
				onCPTrigger(cpRm.triggerId, cpRm, bf2.objectManager.getRootParent(remainingPlayer.getVehicle()), True, None)
			else:
				remainingPlayer.setIsInsideCP(False)
				
	# update flag takeover status if player in a CP radius
	if player == None:
		return
	cp = getOccupyingCP(player)
	if cp != None and player.getVehicle() != None:
		onCPTrigger(cp.triggerId, cp, bf2.objectManager.getRootParent(player.getVehicle()), True, None)		
	else:		
		player.setIsInsideCP(False)
		
	onMissionExitVehicle(player, vehicle)

# handle onPickupKit
def onPickupKit(player, item):
	print("onPickupKit")
	onMissionPickupKit(player, item)
	
def onVehicleFullRepaired(object, attPlayer):
	#print("onVehicleFullRepaired")
	onMissionVehicleFullRepaired(object, attPlayer)

# find cp that player is occupying, if any		
def getOccupyingCP(player):
 	if player == None or not player.isValid():
		return None

	vehicle = player.getVehicle()
	if vehicle == None:
		return None
	playerPos = vehicle.getPosition()
	
	# find closest CP
	closestCP = None
	if len(g_controlPoints) == 0: return None
	for cp in g_controlPoints:
		distanceTo = getVectorDistance(playerPos, cp.getPosition())
		if closestCP == None or distanceTo < closestCPdist:
			closestCP = cp
			closestCPdist = distanceTo
	
	# is the player in radius?
	pcos = bf2.triggerManager.getObjects(closestCP.triggerId)
	for o in pcos:
		if not o: continue
		if o == player.getDefaultVehicle():
			# Player is DEFAULT vehicle - this is needed when called from onEnterVehicle
			return closestCP
		else:
			for p in o.getOccupyingPlayers():
				if p == player:
					return closestCP
	
	return None

# get distance between two positions
def getVectorDistance(pos1, pos2):
	diffVec = [0.0, 0.0, 0.0]
	diffVec[0] = math.fabs(pos1[0] - pos2[0])
	diffVec[1] = math.fabs(pos1[1] - pos2[1])
	diffVec[2] = math.fabs(pos1[2] - pos2[2])

	return math.sqrt(diffVec[0] * diffVec[0] + diffVec[1] * diffVec[1] + diffVec[2] * diffVec[2])
		

# get CP Object from name
def getCPFromName( cpname ):
	global g_controlPoints
	if len(g_controlPoints) == 0: return None
	for cp in g_controlPoints:
		if cp.cp_getParam('name') == cpname:
			if g_debug: print "found cp - ", cpname
			return cp
	return None

def printHeader(cname, comments = None):
	if comments != None:
		print(cname + "::" + sys._getframe(1).f_code.co_name + " <" + comments + ">")
	else:
		print(cname + "::" + sys._getframe(1).f_code.co_name)
	
def notifyResult():
	print("###Success All Missions###")
	
# handle onWeaponOverHeated
def onWeaponOverHeated():
	print("onWeaponOverHeated")
	onMissionWeaponOverHeated()

def onShowNeedRefillAmmoMessage(showMessage):
        onMissionShowNeedRefillAmmoMessage(showMessage)

def onShowWeaponOverHeatMessage(showMessage):
        onMissionShowWeaponOverHeatMessage(showMessage)



class Singleton(object):
        _instance = None
        def __new__(cls, *args, **kwargs):
                if not cls._instance:
                        cls._instance = super(Singleton, cls).__new__(cls, *args, **kwargs)
                return cls._instance

class MissionMessageManager(Singleton):
        def __init__(self, parent):
                pass
        
        def initialize(self):
                self.supplyNeeds = 0
                self.weaponHeats = 0
                self.helpText = ""
                self.helpTextArgs = ""
                self.squadOrderPosition = []
                self.supplyPosition = None
                self.targetEffectsPosition = []
                self.targetEffects = []
                self.targetEffectDestroyed = []
                self.supplyTargetEffect = None
                self.squadOrderIssued = 0
                self.initialized = 1
                self.updateTimer = None

        def setSupplyPosition(self, pos):
                printHeader(self.__class__.__name__)
                self.supplyPosition = pos

        def delSupplyPosition(self):
                self.supplyPosition = None
                self.updateMessage()

        def localPlayerSpawned(self):
                printHeader(self.__class__.__name__)
                self.supplyNeeds = 0
                self.weaponHeats = 0
                self.updateMessage()

        def onPickupKit(self):
                self.supplyNeeds = 0
                self.weaponHeats = 0
                self.updateMessage()

        # handle ShowNeedRefillAmmoMessage
        def onShowNeedRefillAmmoMessage(self, showMessage):
                printHeader(self.__class__.__name__)

                if showMessage == 0:
                        self.supplyNeeds -= 1
                else:
                        self.supplyNeeds += 1
                self.updateMessage()

        # handle ShowWeaponOverHeatMessage
        def onShowWeaponOverHeatMessage(self, showMessage):
                printHeader(self.__class__.__name__)
                if showMessage == 0:
                        self.weaponHeats -= 1
                else:
                        self.weaponHeats += 1
                self.updateMessage()

        def addTargetEffect(self, position):
                for pos in self.targetEffectsPosition:
                        if pos == position:
                                return position
                        
                self.targetEffectsPosition.append(position)
                if self.supplyTargetEffect == None:
                        self.targetEffects.append(bf2.objectManager.spawnObject("ambstat_tutoarrow", position))
                        self.targetEffectDestroyed.append(0)
                else:
                        self.targetEffects.append(-1)
                        self.targetEffectDestroyed.append(1)
                return position

        def delTargetEffect(self, targetEffectPosition):
                for i in range(len(self.targetEffects)):
                        if self.targetEffectsPosition[i] == targetEffectPosition:
                                if self.targetEffectDestroyed[i] == 0:
                                        bf2.objectManager.destroyObject(self.targetEffects[i].getID())
                                del self.targetEffects[i]
                                del self.targetEffectsPosition[i]
                                del self.targetEffectDestroyed[i]
                                break

        def issueSquadOrder(self, team, squadId, pos, orderType):
                printHeader(self.__class__.__name__)
                self.squadOrderIssued = 1
                self.squadOrderTeam = team
                self.squadOrderSquadId = squadId
                self.squadOrderPosition = pos
                self.squadOrderType = orderType

        def setHelp(self, helpText, args = ""):
                printHeader(self.__class__.__name__)
                if helpText.strip() == "" or self.helpText == helpText:
                        return
                self.helpText = helpText
                self.helpTextArgs = args
                self.updateMessage()

        def onUpdate(self, data):
                self.updateTimer.destroy()
                if self.supplyPosition != None and self.supplyNeeds > 0:
                        host.sendEventToFE(EID_PLAYER_NEEDS_REFILL, 0, 0)
                        self.updateTimer = bf2.Timer(self.onUpdate, 1, 0)
                else:
                        self.updateTimer = None
                        
        def updateMessage(self):
                printHeader(self.__class__.__name__)
                print "weapon hits: " + str(self.weaponHeats) + ", supplyNeeds: " + str(self.supplyNeeds)
                if self.supplyPosition != None and self.supplyNeeds > 0:
                        bf2.gameLogic.showHelp("tut_veh_sup_box")
                        bf2.gameLogic.issueSquadOrder(g_team, self.squadOrderSquadId, self.supplyPosition, SOMove)
                        if self.supplyTargetEffect == None:
                                for i in range(len(self.targetEffects)):
                                        if self.targetEffectDestroyed[i] == 0:
                                                self.targetEffectDestroyed[i] = 1
                                                bf2.objectManager.destroyObject(self.targetEffects[i].getID())
                                self.supplyTargetEffect = bf2.objectManager.spawnObject("ambstat_tutoarrow", self.supplyPosition)
                        if self.updateTimer != None:
                                self.updateTimer.destroy()
                        self.updateTimer = bf2.Timer(self.onUpdate, 1, 0)
                elif self.weaponHeats > 0:
                        bf2.gameLogic.showHelp("tut_bas_war_ovh")
                        if self.squadOrderIssued == 1:
                                bf2.gameLogic.issueSquadOrder(self.squadOrderTeam, self.squadOrderSquadId, self.squadOrderPosition, self.squadOrderType)
                else:
                        bf2.gameLogic.showHelp(self.helpText, self.helpTextArgs)
                        if self.squadOrderIssued == 1:
                                bf2.gameLogic.issueSquadOrder(self.squadOrderTeam, self.squadOrderSquadId, self.squadOrderPosition, self.squadOrderType)
                        if self.supplyTargetEffect:
                                bf2.objectManager.destroyObject(self.supplyTargetEffect.getID())
                                if self.supplyTargetEffect != None:
                                        bf2.objectManager.destroyObject(self.supplyTargetEffect.getID())
                                self.supplyTargetEffect = None
                                for i in range(len(self.targetEffects)):
                                        if self.targetEffectDestroyed[i] == 1:
                                                self.targetEffects[i] = bf2.objectManager.spawnObject("ambstat_tutoarrow", self.targetEffectsPosition[i])
                                                self.targetEffectDestroyed[i] = 0

                       
# Mission
class Mission(object):
	def __init__(self, parent):
		printHeader(self.__class__.__name__)
		self.parent = parent
		self.success = False
		self.missionText = ""
		self.missionTextManager = MissionMessageManager(None)

	def setMissionText(self, missionText, missionTextArgs = None):
		self.missionText = missionText
		self.missionTextArgs = missionTextArgs
		printHeader(self.__class__.__name__, self.missionText)

	def onStart(self):
		printHeader(self.__class__.__name__, self.missionText)
		if len(self.missionText) != 0: 
			bf2.gameLogic.sendInGameMissionInfoToFE(True, self.missionText, self.missionTextArgs)

	def onStop(self):
		printHeader(self.__class__.__name__, self.missionText)
		if len(self.missionText) != 0: 
			bf2.gameLogic.sendInGameMissionInfoToFE(False, self.missionText, self.missionTextArgs)

	def notifyResult(self, success):
		if success:
			printHeader(self.__class__.__name__, "<success> to " + self.parent.__class__.__name__)
		else:
			printHeader(self.__class__.__name__, "<failure> to " + self.parent.__class__.__name__)
		self.success = success
		self.parent.onNotifyResult(self)
		
	def onSuccess(self):
		printHeader(self.__class__.__name__)
		self.notifyResult(True)
		
	def onFailure(self):
		printHeader(self.__class__.__name__)
		self.notifyResult(False)
		
	def isSuccess(self):
		if self.success:
			return True
		else:
			return False

	def onNotifyResult(self, subMission):
		if subMission.success:
			printHeader(self.__class__.__name__,  "<success> by " + subMission.__class__.__name__)
		else:
			printHeader(self.__class__.__name__,  "<failure> by " + subMission.__class__.__name__)

	def startMission(self):
		activeMissions.append(self)
		self.onStart()

	def stopMission(self):
		activeMissions.remove(self)
		self.onStop()
		#printHeader(self.__class__.__name__)

	# handle onPickupkit
	def onPickupKit(self, player, item):
		printHeader(self.__class__.__name__)

	# handle onPlayerKilled
	def onPlayerDeath(self, victim):
		printHeader(self.__class__.__name__)

	# handle onPlayerKilled
	def onPlayerKilled(self, victim, attacker, weapon, assists, object, activeItemIndex):
		printHeader(self.__class__.__name__)
			
	# handle onVehicleSpawned
	def onVehicleSpawned(self, vehicle, spawner):
		printHeader(self.__class__.__name__)
	
	# handle onVehicleDestroyedWithWeapon
	def onVehicleDestroyedWithWeapon(self, object, attacker, weapon):
		printHeader(self.__class__.__name__)

	# handle onVehicleFullRepaired
	def onVehicleFullRepaired(self, object, attPlayer):
		#printHeader(self.__class__.__name__)
		setIndentHeader()
	
	# handle onTrigger
	def onTrigger(self, triggerId, cp, vehicle, enter, userData):
		printHeader(self.__class__.__name__)
		
	# handle onCPStatusChange
	def onCPStatusChange(self, cp, top):
		printHeader(self.__class__.__name__)
	
	# handle onPlayerSpawn
	def onPlayerSpawn(self, player, vehicle):
		printHeader(self.__class__.__name__)
		
	# handle onEnterVehicle
	def onEnterVehicle(self, player, vehicle):
		printHeader(self.__class__.__name__)

	# handle onExitVehicle
	def onExitVehicle(self, player, vehicle):
		printHeader(self.__class__.__name__)
	
	# handle onWeaponOverHeated	
	def onWeaponOverHeated(self):
		printHeader(self.__class__.__name__)
		print('WeaponOverHeated!!')
		#bf2.gameLogic.showHelp("tut_bas_war_ovh")

        # handle ShowNeedRefillAmmoMessage
        def onShowNeedRefillAmmoMessage(self, showMessage):
                printHeader(self.__class__.__name__)

        # handle ShowWeaponOverHeatMessage
        def onShowWeaponOverHeatMessage(self, showMessage):
                printHeader(self.__class__.__name__)


# MoveArea_Mission
class MoveArea_Mission(Mission):
	def __init__(self, parent, pos, radius, squadOrder):
		Mission.__init__(self, parent)
		self.pos = pos
		self.radius = radius
		self.squadOrder = squadOrder

	def onStart(self):
		print('MoveArea_Misssion Start!!')
		Mission.onStart(self)
		
		# create area trigger with specific position & radius
		print('Misssion Start End!!')
		self.triggerId = bf2.triggerManager.createPosTrigger(onMissionTrigger, self.pos, self.radius)
		print('OK')

		# issue squad order to player
		if self.squadOrder != SONone:
			print('OK1')
			self.missionTextManager.issueSquadOrder(g_team, 1, self.pos, self.squadOrder)
			print('OK2')
			
		print('OK3')
		self.targetEffect = bf2.objectManager.spawnObject("ambstat_tutoarrow", self.pos)			
		print('OK4')

	def onStop(self):
		Mission.onStop(self)

		if self.targetEffect:
			bf2.objectManager.destroyObject(self.targetEffect.getID())

	def onTrigger(self, triggerId, cp, vehicle, enter, userData):
		printHeader(self.__class__.__name__)
		if enter == True and self.triggerId == triggerId:
			bf2.triggerManager.destroy(self.triggerId)
			self.onSuccess()

# Round_Mission
class Round_Mission(Mission):
	def __init__(self, parent):
		Mission.__init__(self, parent)
		self.assault_mission = Assault_Mission(self)
		self.transport_mission = Transport_Mission(self)
		self.destroyEnemy_Mission = DestroyEnemy_Mission(self)
		self.destroyHeli_Mission = DestroyHeli_Mission(self)
		self.destroyRussianTank_Mission = DestroyRussianTank_Mission(self)
		self.destroyJet_Mission = DestroyJet_Mission(self)

		self.missionTextManager.initialize()
		
	def onStart(self):
		Mission.onStart(self)
		
		bf2.gameLogic.setWorkingCombatArea("CombatArea_1_PvE_Vehicle_easy", True)
		#bf2.gameLogic.setWorkingCombatArea("CombatArea_2_PvE_Vehicle_easy", False)
		bf2.gameLogic.setWorkingCombatArea("CombatArea_3_PvE_Vehicle_easy", False)
		bf2.gameLogic.setWorkingCombatArea("CombatArea_4_PvE_Vehicle_easy", False)
		bf2.gameLogic.setWorkingCombatArea("CombatArea_5_PvE_Vehicle_easy", False)

		self.assault_mission.startMission()
		#self.destroyJet_Mission.startMission()
		
	def onNotifyResult(self, subMission):
		Mission.onNotifyResult(self, subMission)
		if subMission.success:
			if subMission == self.assault_mission:
				self.assault_mission.stopMission()
				self.transport_mission.startMission()
			if subMission == self.transport_mission:
				self.transport_mission.stopMission()
				self.destroyEnemy_Mission.startMission()
			if subMission == self.destroyEnemy_Mission:
				self.destroyEnemy_Mission.stopMission()
				self.destroyHeli_Mission.startMission()
			if subMission == self.destroyHeli_Mission:
				self.destroyHeli_Mission.stopMission()
				self.destroyRussianTank_Mission.startMission()
			if subMission == self.destroyRussianTank_Mission:
				self.destroyRussianTank_Mission.stopMission()
				self.destroyJet_Mission.startMission()
			if subMission == self.destroyJet_Mission:
				self.destroyJet_Mission.stopMission()
			
		if self.assault_mission.isSuccess() and self.transport_mission.isSuccess() and self.destroyEnemy_Mission.isSuccess() and self.destroyHeli_Mission.isSuccess() and self.destroyRussianTank_Mission.isSuccess() and self.destroyJet_Mission.isSuccess():
		#if self.destroyJet_Mission.isSuccess():
			#host.sgl_endGame(2, 3, 0)
			host.sgl_endGame( g_team, bf2.VictoryType.FINISH_PVE, 0 )
			

	def onPickupKit(self, player, item):
		printHeader(self.__class__.__name__)
		if g_localPlayer.index == player.index:
                        self.missionTextManager.onPickupKit()

		
	def onPlayerSpawn(self, player, vehicle):
		Mission.onPlayerSpawn(self, player, vehicle)
		if player.index == g_localPlayer.index:
                        self.missionTextManager.localPlayerSpawned()

        # handle ShowNeedRefillAmmoMessage
        def onShowNeedRefillAmmoMessage(self, showMessage):
                printHeader(self.__class__.__name__)
                self.missionTextManager.onShowNeedRefillAmmoMessage(showMessage)


        # handle ShowWeaponOverHeatMessage
        def onShowWeaponOverHeatMessage(self, showMessage):
                printHeader(self.__class__.__name__)
                self.missionTextManager.onShowWeaponOverHeatMessage(showMessage)


# Assault_Mission
	# Round 1 Mission
class Assault_Mission(Mission):
	def __init__(self, parent):
		Mission.__init__(self, parent)

	def onStart(self):
		Mission.onStart(self)

		ActiveAllSpawnPoint(False)
		ActiveSpawnPoint("sp_pve_vehicle_basic_s", True)
						
		self.pickupBipod_mission = PickupBipod_Mission(self)
		self.pickupBipod_mission.startMission()
				
	def onStop(self):
		Mission.onStop(self)
				
	def onNotifyResult(self, subMission):
		Mission.onNotifyResult(self, subMission)
		if subMission.success:
			if subMission == self.pickupBipod_mission:
				self.pickupBipod_mission.stopMission()
				self.killBot4WithUS_Bipod_Mission = KillBot4WithUS_Bipod_Mission(self)
				self.killBot4WithUS_Bipod_Mission.startMission()
			if subMission == self.killBot4WithUS_Bipod_Mission:
				self.killBot4WithUS_Bipod_Mission.stopMission()
				self.enterUS_APC_Mission = EnterUS_APC_Mission(self)
				self.enterUS_APC_Mission.startMission()
			if subMission == self.enterUS_APC_Mission:
				self.enterUS_APC_Mission.stopMission()
			#	self.moveArea1_Mission = MoveArea1_Mission(self)
			#	self.moveArea1_Mission.startMission()
			#if subMission == self.moveArea1_Mission:
			#	self.moveArea1_Mission.stopMission()

		if self.pickupBipod_mission.isSuccess() and self.killBot4WithUS_Bipod_Mission.isSuccess() and self.enterUS_APC_Mission.isSuccess():
			self.onSuccess()
		#and self.moveArea1_Mission.isSuccess()

	def onSuccess(self):
		# #addScore(10)
		self.notifyResult(True)

# PickupBipod_Mission
class PickupBipod_Mission(Mission):
	def __init__(self, parent):
		Mission.__init__(self,parent)
		self.setMissionText("ina_tut_get_veh", ("tut_wod_veh_lmg"))
		self.pos = (25.515,38.549,-272.394)
		
	def onStart(self):
		Mission.onStart(self)
		
		self.targetEffect = bf2.objectManager.spawnObject("ambstat_tutoarrow", self.pos)
		#self.missionTextManager.issueSquadOrder(2, 1, self.pos, SOMove)
					
	def onStop(self):
		Mission.onStop(self)

		if self.targetEffect:
			bf2.objectManager.destroyObject(self.targetEffect.getID())
			
	def onEnterVehicle(self, player, vehicle):
		if vehicle.templateName == 'us_bipod':
			setIndentHeader()
			print("player use us_bipod")
			self.onSuccess()
	
	def onPlayerSpawn(self, player, vehicle):
		printHeader(self.__class__.__name__)
		self.missionTextManager.setHelp("tut_veh_1_0")
		self.missionTextManager.setHelp("tut_veh_1_1")
		self.missionTextManager.issueSquadOrder(2, 1, self.pos, SOMove)				

# KillBot1WithUS_Bipod_Mission
class KillBot4WithUS_Bipod_Mission(Mission):
	def __init__(self, parent):
		Mission.__init__(self, parent)
		self.numOfkilledAIPlayer = 0
		self.numOfSpawnedAI = 0
		self.initialSpawn = True
		self.enemyBotMap = {}
		self.setMissionText("ina_tut_kil_ene", ("tut_wod_veh_amg","tut_wod_cut_4"))
		
	def onStart(self):
		Mission.onStart(self)
		self.missionTextManager.setHelp("tut_veh_1_2")
		
		ActiveSpawnPoint("sp_pve_vehicle_basic_1_ea_1", True)
		
		self.botID0 = host.console_run( "ai.addBot 1 sp_pve_vehicle_basic_1_ea_1" )
		print("BotID0 : " + self.botID0)
								
	def onStop(self):
		Mission.onStop(self)
	
		ActiveSpawnPoint("sp_pve_vehicle_basic_1_ea_1", False)
		ActiveSpawnPoint("sp_pve_vehicle_basic_1_ea_2", False)
		ActiveSpawnPoint("sp_pve_vehicle_basic_1_ea_3", False)
		ActiveSpawnPoint("sp_pve_vehicle_basic_1_ea_4", False)
		
	def onPlayerSpawn(self, player, vehicle):
		printHeader(self.__class__.__name__)
		print("player : " + player.getName() + " <" + str(player.index) + ">")
		print("vehicle : " + vehicle.templateName)
		#if int(self.botID0) == player.index or int(self.botID1) == player.index or int(self.botID2) == player.index or int(self.botID3) == player.index:
		if (player.getTeam() == 1):
			player.setSpottedTime()
		vehicle.addChild("ambstat_tutoarrow")
		self.enemyBotMap[player.index] = vehicle
		host.console_run( "ai.removeBotBehaviour " + str(player.index) + " Fire")
		host.console_run( "ai.removeBotBehaviour " + str(player.index) + " Avoid")
		host.console_run( "ai.removeBotBehaviour " + str(player.index) + " Change")
		ActiveSpawnPoint("sp_pve_vehicle_basic_1_ea_" + str((self.numOfSpawnedAI%4)+1), False)
		ActiveSpawnPoint("sp_pve_vehicle_basic_1_ea_" + str(((self.numOfSpawnedAI+1)%4)+1), True)
		#host.console_run( "ai.removeBotBehaviour " + str(player.index) + " MoveTo")
		#host.console_run( "ai.removeBotBehaviour " + str(player.index) + " Triggerable")
		self.numOfSpawnedAI += 1
		
		if self.initialSpawn:
			if self.numOfSpawnedAI < 4:
				self.BotID = host.console_run( "ai.addBot 1 sp_pve_vehicle_basic_1_ea_" + str((self.numOfSpawnedAI%4)+1) )
				print("BotID : " + self.BotID)
			else:
				ActiveSpawnPoint("sp_pve_vehicle_basic_1_ea_1", False)
				ActiveSpawnPoint("sp_pve_vehicle_basic_1_ea_2", True)
				self.initialSpawn = False

	def onPlayerKilled(self, victim, attacker, weapon, assists, object, activeItemIndex):
		name = attacker != None and attacker.getName() or "None"
		weaponName = weapon != None and weapon.templateName or "None"
		printHeader(self.__class__.__name__, name + " with " + weaponName)
		if victim != None and victim.isAIPlayer():
			if weapon != None and weapon.templateName == "uslmg_m249saw_stationary":
				#TODO: REMOVE BOT
				self.numOfkilledAIPlayer += 1
				print("Console Command : ai.removeBot 1 " + str(victim.index))			
				host.console_run( "ai.removeBot 1 " + str(victim.index))
				self.enemyBotMap[victim.index].removeChild("ambstat_tutoarrow")

			else:
				self.missionTextManager.setHelp("tut_bas_war_kil",("tut_wod_veh_amg"))
		
		if self.numOfkilledAIPlayer == 4:
			self.onSuccess()
	
	def onEnterVehicle(self, player, vehicle):
		printHeader(self.__class__.__name__)
		if player.index != 1:
			host.console_run( "ai.removeBotBehaviour " + str(player.index) + " Fire")
			host.console_run( "ai.removeBotBehaviour " + str(player.index) + " Avoid")
		else:
			self.missionTextManager.setHelp("tut_veh_1_2")
			
	# handle onExitVehicle
	def onExitVehicle(self, player, vehicle):
		printHeader(self.__class__.__name__)
		self.missionTextManager.setHelp("tut_veh_1_1")

# EnterUS_APC_Mission
class EnterUS_APC_Mission(Mission):
	def __init__(self, parent):
		Mission.__init__(self,parent)
		self.setMissionText("ina_tut_goi_veh", ("tut_wod_veh_apc"))
				
	def onStart(self):
		Mission.onStart(self)
		self.missionTextManager.setHelp("tut_veh_1_3")
		
		self.apcSpawner = GetObjectSpawner("os_pve_vehicle_basic_s_usapc")
		if self.apcSpawner:
			self.apcSpawner.spawner_setParam('active', True)
			print("APC Spawner Name : " + self.apcSpawner.getName())
			self.apcSpawner.spawner_spawn(2)
		
		self.missionTextManager.issueSquadOrder(g_team, 1, (33.441,37.553,-257.497), SOMove)
									
	def onStop(self):
		Mission.onStop(self)

		ActiveSpawnPoint("sp_pve_vehicle_basic_s_usbot_0", True)
		ActiveSpawnPoint("sp_pve_vehicle_basic_s_usbot_1", False)
		ActiveSpawnPoint("sp_pve_vehicle_basic_s_usbot_2", False)
		ActiveSpawnPoint("sp_pve_vehicle_basic_s", True)
			
		if self.vehicle:
			self.vehicle.removeChild("ambstat_tutoarrow")
			
	# handle onVehicleSpawned
	def onVehicleSpawned(self, vehicle, spawner):
		printHeader(self.__class__.__name__)
						
		if vehicle.templateName == "usapc_lav25":
			vehicle.addChild("ambstat_tutoarrow")
			self.vehicle = vehicle
			# host.console_run( "ai.setVehicleSeatOnlyAI " + str(vehicle.getID()))
			
		
			
	def onEnterVehicle(self, player, vehicle):
		global g_US_APC
		global g_US_APC_First_Seat
		
		print('player.id = ' + str(player.index) + ': vehicle.id = ' + str(vehicle.getID()))
		g_US_APC_First_Seat = vehicle.getID()
		
		if player.index == 1 and vehicle.templateName == 'usapc_lav25':
			setIndentHeader()
			print("player entered US_APC")
			g_US_APC = vehicle
			ActiveAllSpawnPoint(False)
			ActiveSpawnPoint("sp_pve_vehicle_basic_s", False)
			ActiveSpawnPoint("sp_pve_vehicle_basic_s_usbot_0", True)
			ActiveSpawnPoint("sp_pve_vehicle_basic_s_usbot_1", True)
			ActiveSpawnPoint("sp_pve_vehicle_basic_s_usbot_2", True)

			global g_ourForceID0
			global g_ourForceID1
			global g_ourForceID2
			
			g_ourForceID0 = host.console_run( "ai.addBot 2 sp_pve_vehicle_basic_s_usbot_0" )
			g_ourForceID1 = host.console_run( "ai.addBot 2 sp_pve_vehicle_basic_s_usbot_1" )
			g_ourForceID2 = host.console_run( "ai.addBot 2 sp_pve_vehicle_basic_s_usbot_2" )
			
			print("Force ID 0 : " + g_ourForceID0)
			print("Force ID 1 : " + g_ourForceID1)
			print("Force ID 2 : " + g_ourForceID2)
			
			self.onSuccess()
	
	def onPlayerSpawn(self, player, vehicle):
		printHeader(self.__class__.__name__)
		host.console_run( "ai.removeBotBehaviour " + str(player.index) + " Fire")
		print("player : " + player.getName() + " <" + str(player.index) + ">")
		#print("vehicle : " + vehicle.templateName)
		#host.console_run( "ai.removeBotBehaviour " + str(player.index) + " Fire")
		#host.console_run( "ai.removeBotBehaviour " + str(player.index) + " Avoid")
	
	# handle onExitVehicle
	# from US_Bipod
	def onExitVehicle(self, player, vehicle):
		printHeader(self.__class__.__name__)
		self.missionTextManager.setHelp("tut_veh_1_4")

# MoveArea1_Mission
class MoveArea1_Mission(MoveArea_Mission):
	def __init__(self, parent):
		MoveArea_Mission.__init__(self, parent, (32.873,38.419,-212.245), 1, SOMove)
				
		self.vehicleSeatForce0 = 0
		self.vehicleSeatForce1 = 0
		self.vehicleSeatForce2 = 0
		
	def onStart(self):
		print('MoveArea1_Misssion Start!!')
		MoveArea_Mission.onStart(self)

		self.missionTextManager.setHelp("tut_bas_mov_tac")

	def onTrigger(self, triggerId, cp, vehicle, enter, userData):
		printHeader(self.__class__.__name__)
		if vehicle.templateName == 'usapc_lav25':
			if enter == True and self.triggerId == triggerId:
				bf2.triggerManager.destroy(self.triggerId)
				self.onSuccess()
		else:
			self.missionTextManager.setHelp("tut_bas_war_mov",("tut_wod_veh_apc"))
			printHeader('You must move to this area with US_APC')
	
	def onPlayerSpawn(self, player, vehicle):
		printHeader(self.__class__.__name__)
		print("player : " + player.getName() + " <" + str(player.index) + ">")
		print("vehicle : " + vehicle.templateName)
	
	# handle onVehicleSpawned
	def onVehicleSpawned(self, vehicle, spawner):
		global g_US_APC_First_Seat
		global g_US_APC
		
		printHeader(self.__class__.__name__)

		if vehicle.templateName == "usapc_lav25":
			g_US_APC = vehicle
			g_US_APC_First_Seat = vehicle.getID()
			
	def onExitVehicle(self, player, vehicle):
		printHeader(self.__class__.__name__)
		
		global g_ourForceID0
		global g_ourForceID1
		global g_ourForceID2
		
		print("Exit Player : " + str(player.index) + " Vehicle ID : " + str(vehicle.getID()))
		print( 'Do not Exit on Mission' )
		print("vehicle.templatename : " + vehicle.templateName + "Vehicle ID : " + str(vehicle.getID()))
		#print(str(g_ourForceID0))
		#print(str(g_ourForceID1))
		#print(str(g_ourForceID2))
		
		if int(g_ourForceID0) == int(player.index):
			#print("Vehicle Seat Force0 : " + str(vehicle.getID()))
			self.vehicleSeatForce0 = vehicle.getID()
		elif int(g_ourForceID1) == int(player.index):
			#print("Vehicle Seat Force1 : " + str(vehicle.getID()))
			self.vehicleSeatForce1 = vehicle.getID()
		elif int(g_ourForceID2) == int(player.index):
			#print("Vehicle Seat Force2 : " + str(vehicle.getID()))
			self.vehicleSeatForce2 = vehicle.getID()
		
		self.missionTextManager.setHelp("tut_bas_war_mov",("tut_wod_veh_apc"))
			
	def onEnterVehicle(self, player, vehicle):
		global g_US_APC_First_Seat
		
		printHeader(self.__class__.__name__)
		print('player.id = ' + str(player.index) + ': vehicle.id = ' + str(vehicle.getID()))
					
		if player.index == 1 and vehicle.templateName.find('usapc') != -1:
			self.missionTextManager.setHelp("tut_bas_mov_tac")
			setIndentHeader()
			print("player entered US_APC")
			# if g_US_APC_First_Seat != -1 and vehicle.getID() != g_US_APC_First_Seat:
			# 	host.console_run( "ai.addBotIntoVehicle 2 1 " + str(g_US_APC_First_Seat))

	def onPlayerSpawn(self, player, vehicle):
		printHeader(self.__class__.__name__)
		host.console_run( "ai.removeBotBehaviour " + str(player.index) + " Fire")
		print("player : " + player.getName() + " <" + str(player.index) + ">")

# Transport_Mission
	#Round 2 Mission
class Transport_Mission(Mission):
	# __init__
	def __init__(self, parent):
		Mission.__init__(self, parent)

	# onStart
	def onStart(self):
		Mission.onStart(self)
		
		#bf2.gameLogic.setWorkingCombatArea("CombatArea_2_PvE_Vehicle_easy", True)
		#bf2.gameLogic.setWorkingCombatArea("CombatArea_1_PvE_Vehicle_easy", False)
		
		ActiveAllSpawnPoint(False)
		ActiveSpawnPoint("sp_pve_vehicle_basic_2_respawn", True)
		
		self.moveArea2_Mission = MoveArea2_Mission(self)
		self.moveArea2_Mission.startMission()
				
	def onStop(self):
		Mission.onStop(self)
				
	# onNotifyResult
	def onNotifyResult(self, subMission):
		Mission.onNotifyResult(self, subMission)
		if subMission.success == True:
			if subMission == self.moveArea2_Mission:
				self.moveArea2_Mission.stopMission()
				#self.repair_mission = Repair_Mission(self)
				#self.repair_mission.startMission()
			
		if self.moveArea2_Mission.isSuccess():
			self.onSuccess()

	# onSuccess
	def onSuccess(self):
		# #addScore(10)
		self.notifyResult(True)

# MoveArea2_Mission
class MoveArea2_Mission(MoveArea_Mission):
	def __init__(self, parent):
		MoveArea_Mission.__init__(self, parent, (21.000,33.000,-136.000), 1, SOMove)
		self.setMissionText("ina_tut_mov_cp", ("CPNAME_GO_16_city"))
				
	def onStart(self):
		MoveArea_Mission.onStart(self)

                self.missionTextManager.setHelp("tut_veh_2_3")
                self.changeHelpTextTriggerId = bf2.triggerManager.createPosTrigger(self.onChangeHelpTextTrigger, (21.000,33.000,-136.000), 100)
		
		self.apcSpawner = GetObjectSpawner("os_pve_vehicle_basic_s_usapc")
		if self.apcSpawner:
			self.apcSpawner.spawner_setParam('active', False)

        def onChangeHelpTextTrigger(self, triggerId, cp, vehicle, enter, userData):
                if enter == True and self.changeHelpTextTriggerId == triggerId and vehicle.templateName == 'usapc_lav25':
                        self.missionTextManager.setHelp("tut_veh_2_0")
                        bf2.triggerManager.destroy(self.changeHelpTextTriggerId)
				
	def onTrigger(self, triggerId, cp, vehicle, enter, userData):
		printHeader(self.__class__.__name__)
		if vehicle.templateName == 'usapc_lav25':
			if enter == True and self.triggerId == triggerId:
				bf2.triggerManager.destroy(self.triggerId)
				host.console_run( "ai.removeBot 2 2")
				host.console_run( "ai.removeBot 2 3")
				host.console_run( "ai.removeBot 2 4")
				self.onSuccess()
		else:
			printHeader('You must move to this area with US_APC')
			self.missionTextManager.setHelp("tut_bas_war_mov",("tut_wod_veh_apc"))
	
	# handle onVehicleDestroyedWithWeapon
	def onVehicleDestroyedWithWeapon(self, object, attacker, weapon):
		printHeader(self.__class__.__name__)
		
		if object.templateName == 'usapc_lav25':
			self.apcSpawner = GetObjectSpawner("os_pve_vehicle_basic_s_usapc_2")
			if self.apcSpawner:
				self.apcSpawner.spawner_setParam('active', True)
				self.apcSpawner.spawner_spawn(2)
	
	# handle onVehicleSpawned
	def onVehicleSpawned(self, vehicle, spawner):
		global g_US_APC_First_Seat
		global g_US_APC
				
		printHeader(self.__class__.__name__)

		if vehicle.templateName == "usapc_lav25":
			g_US_APC = vehicle
			g_US_APC_First_Seat = vehicle.getID()
	
	def onEnterVehicle(self, player, vehicle):
		global g_US_APC_First_Seat
		
		printHeader(self.__class__.__name__)
		print('player.id = ' + str(player.index) + ': vehicle.id = ' + str(vehicle.getID()))
					
		if player.index == 1 and vehicle.templateName.find('usapc') != -1:
			self.missionTextManager.setHelp("tut_veh_2_3")
			setIndentHeader()
			print("player entered US_APC")
			# if g_US_APC_First_Seat != -1 and vehicle.getID() != g_US_APC_First_Seat:
			# 	host.console_run( "ai.addBotIntoVehicle 2 1 " + str(g_US_APC_First_Seat))

	# handle onExitVehicle
	def onExitVehicle(self, player, vehicle):
		printHeader(self.__class__.__name__)
		self.missionTextManager.setHelp("tut_veh_1_4")
			
# DestroyEnemy_Mission
	#Round 3 Mission
class DestroyEnemy_Mission(Mission):
	# __init__
	def __init__(self, parent):
		Mission.__init__(self, parent)

	# onStart
	def onStart(self):
		Mission.onStart(self)
				
		ActiveAllSpawnPoint(False)
		ActiveSpawnPoint("sp_pve_vehicle_basic_2_respawn", False)
		ActiveSpawnPoint("sp_pve_vehicle_basic_3_respawn", True)
		
		bf2.gameLogic.setWorkingCombatArea("CombatArea_3_PvE_Vehicle_easy", True)
		bf2.gameLogic.setWorkingCombatArea("CombatArea_1_PvE_Vehicle_easy", False)

		self.pickupAntiTankMissile_Mission = PickupAntiTankMissile_Mission(self)
		self.pickupAntiTankMissile_Mission.startMission()
		
	def onStop(self):
		Mission.onStop(self)
		
		#bf2.gameLogic.setWorkingCombatArea("CombatArea_3_PvE_Vehicle_easy", False)
		
	# onNotifyResult
	def onNotifyResult(self, subMission):
		Mission.onNotifyResult(self, subMission)
		if subMission.success == True:
			if subMission == self.pickupAntiTankMissile_Mission:
				self.pickupAntiTankMissile_Mission.stopMission()
				self.destroyEnemyTank_Mission = DestroyEnemyTank_Mission(self)
				self.destroyEnemyTank_Mission.startMission()
			if subMission == self.destroyEnemyTank_Mission:
				self.destroyEnemyTank_Mission.stopMission()
			
		if self.pickupAntiTankMissile_Mission.isSuccess() and self.destroyEnemyTank_Mission.isSuccess():
			self.onSuccess()

	# onSuccess
	def onSuccess(self):
		# #addScore(10)
		self.notifyResult(True)
		
# PickupAntiTankMissile_Mission
class PickupAntiTankMissile_Mission(Mission):
	def __init__(self, parent):
		Mission.__init__(self,parent)
		self.setMissionText("ina_tut_get_veh", ("tut_wod_veh_lat"))
		self.pos = GetObjectSpawnerPosition("cp_pve_vehicle_basic_3_at")
		self.initialSpawn = True
		
	def onStart(self):
		global g_US_APC
		global g_rusTankID1
		global g_rusTankID2
		
		Mission.onStart(self)
		self.missionTextManager.setHelp("tut_veh_2_1")
		self.missionTextManager.issueSquadOrder(2, 1, self.pos, SOMove)
		
		self.targetEffect = bf2.objectManager.spawnObject("ambstat_tutoarrow", self.pos)
			
		self.apcSpawner = GetObjectSpawner("os_pve_vehicle_basic_s_usapc2")
		if self.apcSpawner:
			self.apcSpawner.spawner_setParam('active', False)
										
		ActiveSpawnPoint("cp_pve_vehicle_basic_3_ea_1", True)
		ActiveSpawnPoint("cp_pve_vehicle_basic_3_ea_2", True)
		#ActiveSpawnPoint("cp_pve_vehicle_basic_3_ea_2", False)
		
		self.tank1Spawner = GetObjectSpawner("os_pve_vehicle_basic_3_ea_tank")
		if self.tank1Spawner:
			self.tank1Spawner.spawner_setParam('active', True)
			print("Russia Tank Spawner Name : " + self.tank1Spawner.getName())
			g_rusTankID1 = self.tank1Spawner.spawner_spawn(1)
			print("g_rusTankID1 : " + str(g_rusTankID1))
		
		self.tank2Spawner = GetObjectSpawner("os_pve_vehicle_basic_3_ea_tank_0")
		if self.tank2Spawner:
			self.tank2Spawner.spawner_setParam('active', True)
			print("Russia Tank Spawner Name : " + self.tank2Spawner.getName())
			g_rusTankID2 = self.tank2Spawner.spawner_spawn(1)
							
	def onStop(self):
		Mission.onStop(self)

		if self.targetEffect:
			bf2.objectManager.destroyObject(self.targetEffect.getID())
	
	def onPlayerSpawn(self, player, vehicle):
		global g_ourForceID0
		global g_ourForceID1
		global g_ourForceID2
		
		if (player.getTeam() == 1):
			player.setSpottedTime()
			
		printHeader(self.__class__.__name__)
		print("player : " + player.getName() + " <" + str(player.index) + ">")
		print("vehicle : " + vehicle.templateName)
		host.console_run( "ai.removeBotBehaviour " + str(player.index) + " Fire")
		
		host.console_run( "ai.removeBotBehaviour " + str(g_ourForceID0) + " Fire")
		host.console_run( "ai.removeBotBehaviour " + str(g_ourForceID1) + " Fire")
		host.console_run( "ai.removeBotBehaviour " + str(g_ourForceID2) + " Fire")
			
	# handle onVehicleSpawned
	def onVehicleSpawned(self, vehicle, spawner):
		global g_rusTankID1
		global g_rusTankID2
		
		printHeader(self.__class__.__name__)
		
		if vehicle.templateName == "rutnk_t90":
			print("Russia Tank ID : " + str(vehicle.getID()))
			vehicle.addChild("ambstat_tutoarrow")
		
			if g_rusTankID1 == -1:
				g_rusTankID1 = int(vehicle.getID())
				self.tank1BotID = host.console_run( "ai.addBot 1 cp_pve_vehicle_basic_3_ea_1" )
			elif g_rusTankID2 == -1:
				g_rusTankID2 = int(vehicle.getID())
				self.tank2BotID = host.console_run( "ai.addBot 1 cp_pve_vehicle_basic_3_ea_2" )
	
	# handle onVehicleDestroyedWithWeapon
	def onVehicleDestroyedWithWeapon(self, object, attacker, weapon):
		global g_rusTankID1
		global g_rusTankID2
				
		printHeader(self.__class__.__name__)
		self.destroyedObj = int(object.getID())
		print( "Tank 1 ID : " + str(g_rusTankID1) + ":" )
		print( "Tank 2 ID : " + str(g_rusTankID2) + ":" )
		print( "Destroyed Object ID : " + str(self.destroyedObj) + ":")
				
		if self.destroyedObj == int(g_rusTankID1):
			g_rusTankID1 = -1
			self.missionTextManager.setHelp("tut_bas_war_veh",("tut_wod_veh_lat","tut_wod_veh_tnk"))
		elif self.destroyedObj == int(g_rusTankID2):
			g_rusTankID2 = -1
			self.missionTextManager.setHelp("tut_bas_war_veh",("tut_wod_veh_lat","tut_wod_veh_tnk"))
					
	# handle onPlayerKilled
	def onPlayerKilled(self, victim, attacker, weapon, assists, object, activeItemIndex):
		printHeader(self.__class__.__name__)
		print('self.tank1BotID = ' + str(self.tank1BotID))
		print('self.tank2BotID = ' + str(self.tank2BotID))

		if victim.isAIPlayer():
			print("Console Command : ai.removeBot 1 " + str(victim.index))			
			host.console_run( "ai.removeBot 1 " + str(victim.index))

	def onEnterVehicle(self, player, vehicle):
		global g_rusTankID1
		global g_ourForceID0
		global g_ourForceID1
		global g_ourForceID2
		
		printHeader(self.__class__.__name__)
		
		if vehicle.getID() == g_rusTankID1 and self.initialSpawn:
			#ActiveSpawnPoint("cp_pve_vehicle_basic_3_ea_1", False)
			#ActiveSpawnPoint("cp_pve_vehicle_basic_3_ea_2", True)
			self.initialSpawn = False
		
		host.console_run( "ai.removeBotBehaviour " + str(g_ourForceID0) + " Fire")
		host.console_run( "ai.removeBotBehaviour " + str(g_ourForceID1) + " Fire")
		host.console_run( "ai.removeBotBehaviour " + str(g_ourForceID2) + " Fire")
		
		if int(player.index) == 1 and vehicle.templateName == 'ats_tow':
			setIndentHeader()
			print("player use ats_tow")
			
			if g_US_APC:
				g_US_APC.setDamage(50)
				
			self.onSuccess()
	
	def onExitVehicle(self, player, vehicle):	
		global g_ourForceID0
		global g_ourForceID1
		global g_ourForceID2
		
		printHeader(self.__class__.__name__)
		
		host.console_run( "ai.removeBotBehaviour " + str(g_ourForceID0) + " Fire")
		host.console_run( "ai.removeBotBehaviour " + str(g_ourForceID1) + " Fire")
		host.console_run( "ai.removeBotBehaviour " + str(g_ourForceID2) + " Fire")
		self.missionTextManager.issueSquadOrder(2, 1, self.pos, SOMove)

		# from US_APC
		self.missionTextManager.setHelp("tut_veh_2_2")
			
# DestroyEnemyTank_Mission
class DestroyEnemyTank_Mission(Mission):
	def __init__(self, parent):
		Mission.__init__(self,parent)
		self.setMissionText("ina_tut_kil_veh", ("tut_wod_veh_lat","tut_wod_veh_tnk"))
		self.tank1BotID = -1
		self.tank2BotID = -1
		self.killedEnemy = 0
		self.bKilledWithATSTow = False
				
	def onStart(self):
		global g_ourForceID0
		global g_ourForceID1
		global g_ourForceID2
		
		Mission.onStart(self)
		self.missionTextManager.setHelp("tut_veh_3_0")
				
		host.console_run( "ai.removeBotBehaviour " + str(g_ourForceID0) + " Fire")
		host.console_run( "ai.removeBotBehaviour " + str(g_ourForceID1) + " Fire")
		host.console_run( "ai.removeBotBehaviour " + str(g_ourForceID2) + " Fire")
		
		self.tank1Spawner = GetObjectSpawner("os_pve_vehicle_basic_3_ea_tank")
		self.tank2Spawner = GetObjectSpawner("os_pve_vehicle_basic_3_ea_tank_0")
														
	def onStop(self):
		Mission.onStop(self)
		ActiveSpawnPoint("cp_pve_vehicle_basic_3_ea_1", False)
		ActiveSpawnPoint("cp_pve_vehicle_basic_3_ea_2", False)
			
	# handle onVehicleSpawned
	def onVehicleSpawned(self, vehicle, spawner):
		global g_rusTankID1
		global g_rusTankID2
		
		printHeader(self.__class__.__name__)
		
		if vehicle.templateName == "rutnk_t90":
			print("Russia Tank ID : " + str(vehicle.getID()))
			vehicle.addChild("ambstat_tutoarrow")
		
			if g_rusTankID1 == -1:
				g_rusTankID1 = int(vehicle.getID())
				self.tank1BotID = host.console_run( "ai.addBot 1 cp_pve_vehicle_basic_3_ea_1" )
			elif g_rusTankID2 == -1:
				g_rusTankID2 = int(vehicle.getID())
				self.tank2BotID = host.console_run( "ai.addBot 1 cp_pve_vehicle_basic_3_ea_2" )
	
	# handle onPlayerKilled
	def onPlayerKilled(self, victim, attacker, weapon, assists, object, activeItemIndex):
		global g_ourForceID0
		global g_ourForceID1
		global g_ourForceID2
		
		printHeader(self.__class__.__name__)
		print('self.tank1BotID = ' + str(self.tank1BotID))
		print('self.tank2BotID = ' + str(self.tank2BotID))

		if victim.isAIPlayer():
		#and self.bKilledWithATSTow == True
			print("Console Command : ai.removeBot 1 " + str(victim.index))			
			host.console_run( "ai.removeBot 1 " + str(victim.index))
		
		host.console_run( "ai.removeBotBehaviour " + str(g_ourForceID0) + " Fire")
		host.console_run( "ai.removeBotBehaviour " + str(g_ourForceID1) + " Fire")
		host.console_run( "ai.removeBotBehaviour " + str(g_ourForceID2) + " Fire")
							
	# handle onVehicleDestroyedWithWeapon
	def onVehicleDestroyedWithWeapon(self, object, attacker, weapon):
		global g_rusTankID1
		global g_rusTankID2
		global g_ourForceID0
		global g_ourForceID1
		global g_ourForceID2
		
		host.console_run( "ai.removeBotBehaviour " + str(g_ourForceID0) + " Fire")
		host.console_run( "ai.removeBotBehaviour " + str(g_ourForceID1) + " Fire")
		host.console_run( "ai.removeBotBehaviour " + str(g_ourForceID2) + " Fire")
		
		printHeader(self.__class__.__name__)
		self.destroyedObj = int(object.getID())
		print( "Tank 1 ID : " + str(g_rusTankID1) + ":" )
		print( "Tank 2 ID : " + str(g_rusTankID2) + ":" )
		print( "Destroyed Object ID : " + str(self.destroyedObj) + ":")
		print( "WeaponName : " + weapon.templateName )
		
		if self.destroyedObj == int(g_rusTankID1):
			g_rusTankID1 = -1
			if weapon.templateName == 'ats_tow_launcher':
				g_rusTankID1 = 0
				object.removeChild("ambstat_tutoarrow")
				self.tank1Spawner.spawner_setParam('active', False)
				ActiveSpawnPoint("cp_pve_vehicle_basic_3_ea_1", False)
				self.killedEnemy += 1
				self.bKilledWithATSTow = True
			else:
				self.missionTextManager.setHelp("tut_bas_war_veh",("tut_wod_veh_lat","tut_wod_veh_tnk"))
		elif self.destroyedObj == int(g_rusTankID2):
			g_rusTankID2 = -1
			if weapon.templateName == 'ats_tow_launcher':
				g_rusTankID2 = 0
				object.removeChild("ambstat_tutoarrow")
				self.tank2Spawner.spawner_setParam('active', False)
				ActiveSpawnPoint("cp_pve_vehicle_basic_3_ea_2", False)
				self.killedEnemy += 1
				self.bKilledWithATSTow = True
			else:
				self.missionTextManager.setHelp("tut_bas_war_veh",("tut_wod_veh_lat","tut_wod_veh_tnk"))
				
		if self.killedEnemy == 2:
			self.tank1Spawner.spawner_setParam('active', False)
			ActiveSpawnPoint("cp_pve_vehicle_basic_3_ea_1", False)
			self.tank2Spawner.spawner_setParam('active', False)
			ActiveSpawnPoint("cp_pve_vehicle_basic_3_ea_2", False)
			self.onSuccess()
			
	def onPlayerSpawn(self, player, vehicle):
		printHeader(self.__class__.__name__)
		
		if (player.getTeam() == 1):
			player.setSpottedTime()
			host.console_run( "ai.removeBotBehaviour " + str(player.index) + " Fire")
	
	def onEnterVehicle(self, player, vehicle):
		global g_ourForceID0
		global g_ourForceID1
		global g_ourForceID2
		
		printHeader(self.__class__.__name__)
				
		host.console_run( "ai.removeBotBehaviour " + str(g_ourForceID0) + " Fire")
		host.console_run( "ai.removeBotBehaviour " + str(g_ourForceID1) + " Fire")
		host.console_run( "ai.removeBotBehaviour " + str(g_ourForceID2) + " Fire")
		
	def onExitVehicle(self, player, vehicle):	
		global g_ourForceID0
		global g_ourForceID1
		global g_ourForceID2
		
		printHeader(self.__class__.__name__)
		
		host.console_run( "ai.removeBotBehaviour " + str(g_ourForceID0) + " Fire")
		host.console_run( "ai.removeBotBehaviour " + str(g_ourForceID1) + " Fire")
		host.console_run( "ai.removeBotBehaviour " + str(g_ourForceID2) + " Fire")

# DestroyHeli_Mission
	# Round 4 Mission
class DestroyHeli_Mission(Mission):		
	def __init__(self, parent):
		Mission.__init__(self, parent)

	def onStart(self):
		Mission.onStart(self)
		
		ActiveAllSpawnPoint(False)
		ActiveSpawnPoint("sp_pve_vehicle_basic_3_respawn", True)
		
		self.destroyHeliWithAAV_Mission = DestroyHeliWithAAV_Mission(self)
		self.destroyHeliWithAAV_Mission.startMission()

		self.missionTextManager.setSupplyPosition(GetObjectSpawnerPosition("os_pve_vehicle_basic_3_supply"))
		
	def onStop(self):
		Mission.onStop(self)
                self.missionTextManager.delSupplyPosition()
				
	def onNotifyResult(self, subMission):
		Mission.onNotifyResult(self, subMission)
		if subMission.success:
			print("Success")

			if subMission == self.destroyHeliWithAAV_Mission:
				self.destroyHeliWithAAV_Mission.stopMission()

		if self.destroyHeliWithAAV_Mission.destroyedHeli == 2:
			self.onSuccess()

			
	def onSuccess(self):
		# #addScore(10)
		self.notifyResult(True)
	
	# handle onPlayerKilled
	def onPlayerKilled(self, victim, attacker, weapon, assists, object, activeItemIndex):
		#name = attacker.getName()
		#printHeader(self.__class__.__name__, name + " with " + weapon.templateName)
		if victim.isAIPlayer():
			print("Console Command : ai.removeBot 1 " + str(victim.index))			
			host.console_run( "ai.removeBot 1 " + str(victim.index))

# DestroyHeliWithAAV_Mission
class DestroyHeliWithAAV_Mission(Mission):
	def __init__(self, parent):
		Mission.__init__(self,parent)
		self.setMissionText("ina_tut_kil_veh", ("tut_wod_veh_ana","tut_wod_veh_hel"))
	
		self.initialSpawn = True
		self.heli1 = None
		self.heli2 = None
		self.heli1ID = 0
		self.heli2ID = 0
		self.destroyedHeli = 0
		self.botID0 = -1
		self.botID1 = -1
		self.successEnterAAV = False
				
	def onStart(self):
		Mission.onStart(self)
		
		self.missionTextManager.setHelp("tut_veh_3_1")
		self.missionTextManager.issueSquadOrder(2, 1, (60.733,36.765,-116.149), SOMove)
		
		self.apcSpawner = GetObjectSpawner("cp_pve_vehicle_basic_3_aav")
		if self.apcSpawner:
			self.apcSpawner.spawner_setParam('active', True)
			print("AAV Spawner Name : " + self.apcSpawner.getName())
			self.apcSpawner.spawner_spawn(2)

		# helicopter spawn
		ActiveSpawnPoint("cp_pve_vehicle_basic_3_ea_3", True)
		ActiveSpawnPoint("cp_pve_vehicle_basic_3_ea_4", True)
		
		self.heli1Spawner = GetObjectSpawner("cp_pve_vehicle_basic_3_ea_attakheli")
		if self.heli1Spawner:
			self.heli1Spawner.spawner_setParam('active', True)
			print("Enemy Heli Spawner Name : " + self.heli1Spawner.getName())
			g_rusHeliID1 = self.heli1Spawner.spawner_spawn(1)
				
		#host.console_run( "ai.addBot 1 cp_pve_vehicle_basic_3_ea_3" )
		
		self.heli2Spawner = GetObjectSpawner("cp_pve_vehicle_basic_3_ea_attakheli_0")
		if self.heli2Spawner:
			self.heli2Spawner.spawner_setParam('active', True)
			print("Enemy Heli Spawner Name : " + self.heli2Spawner.getName())
			g_rusHeliID2 = self.heli2Spawner.spawner_spawn(1)
													
	def onStop(self):
		global g_US_AAV
		
		Mission.onStop(self)
		
		ActiveSpawnPoint("cp_pve_vehicle_basic_3_ea_3", False)
		ActiveSpawnPoint("cp_pve_vehicle_basic_3_ea_4", False)
		if self.apcSpawner:
			self.apcSpawner.spawner_setParam('active', False)
			
	def onPlayerSpawn(self, player, vehicle):
		printHeader(self.__class__.__name__)
		print("player : " + player.getName() + " <" + str(player.index) + ">")
		print("vehicle : " + vehicle.templateName)
		print("self.botID0 : " + self.botID0)
		print("self.botID1 : " + self.botID1)
		
		if (player.getTeam() == 1):
			player.setSpottedTime()
			
		host.console_run( "ai.removeBotBehaviour " + str(player.index) + " Fire")
		host.console_run( "ai.removeBotBehaviour " + str(player.index) + " Avoid")
	
		if (player.index == int(self.botID1)):
			host.console_run( "ai.botSetWaypoints_Patrol3d "+str(player.index)+" 200.0 3 92.501,100.000,-43.280 116.154,100.000,-108.748 201.306,100.000,-85.849" )
		else:
			host.console_run( "ai.botSetWaypoints_Patrol3d "+str(player.index)+" 200.0 3 92.501,50.000,-43.280 116.154,50.000,-108.748 201.306,50.000,-85.849" )

	# handle onVehicleSpawned
	def onVehicleSpawned(self, vehicle, spawner):
		global g_US_AAV
		global g_rusHeliID1
		global g_rusHeliID2
	
		printHeader(self.__class__.__name__)
		print('onVehicleSpawned : vehicle ' + vehicle.templateName + " " + spawner.getName().lower() )
		
		if vehicle.templateName == "usaav_m6":
			vehicle.addChild("ambstat_tutoarrow")
			self.vehicle = vehicle
			g_US_AAV = vehicle

		if vehicle.templateName == "ahe_havoc":
			print("Enemy Heli ID : " + str(vehicle.getID()))
			vehicle.addChild("ambstat_tutoarrow")
			
			if 'cp_pve_vehicle_basic_3_ea_attakheli' == str(spawner.getName().lower()):
				g_rusHeliID1 = int(vehicle.getID())
				self.botID0 = host.console_run( "ai.addBot 1 cp_pve_vehicle_basic_3_ea_3" )
			elif 'cp_pve_vehicle_basic_3_ea_attakheli_0' == str(spawner.getName().lower()):
				g_rusHeliID2 = int(vehicle.getID())
				self.botID1 = host.console_run( "ai.addBot 1 cp_pve_vehicle_basic_3_ea_4" )
				
			if vehicle.templateName == "usaav":
				g_US_AAV = vehicle
	
	# handle onPlayerKilled
	def onPlayerKilled(self, victim, attacker, weapon, assists, object, activeItemIndex):
		name = attacker != None and attacker.getName() or "None"
		weaponName = weapon != None and weapon.templateName or "None"
		printHeader(self.__class__.__name__, name + " with " + weaponName)
		if victim != None and victim.isAIPlayer():
			print("Console Command : ai.removeBot 1 " + str(victim.index))			
			host.console_run( "ai.removeBot 1 " + str(victim.index))
				
	# handle onVehicleDestroyedWithWeapon
	def onVehicleDestroyedWithWeapon(self, object, attacker, weapon):
		global g_rusHeliID1
		global g_rusHeliID2
		
		self.destroyedObj = int(object.getID())
		#print( "Heli 1 ID : " + str(g_rusHeliID1) + ":" )
		#print( "Heli 2 ID : " + str(g_rusHeliID2) + ":" )
		#print( "Destroyed Object ID : " + str(object.getID()) + ":")
		#print( "WeaponName : " + weapon.templateName )
				
		if self.destroyedObj == int(g_rusHeliID1):
			g_rusHeliID1 = -1
			if weapon.templateName == 'usaav_m6_barrel' or weapon.templateName == 'usaav_m6_stinger_launcher':
				g_rusHeliID1 = 0
				self.botID0 = -1
				object.removeChild("ambstat_tutoarrow")
				self.heli1Spawner.spawner_setParam('active', False)
				ActiveSpawnPoint("cp_pve_vehicle_basic_3_ea_3", False)
				self.destroyedHeli += 1
			elif self.successEnterAAV == True:
				self.missionTextManager.setHelp("tut_bas_war_veh",("tut_wod_veh_lat","tut_wod_veh_tnk"))
			
		elif self.destroyedObj == int(g_rusHeliID2):
			g_rusHeliID2 = -1
			if weapon.templateName == 'usaav_m6_barrel' or weapon.templateName == 'usaav_m6_stinger_launcher':
				g_rusHeliID2 = 0
				self.botID1 = -1
				object.removeChild("ambstat_tutoarrow")
				self.heli2Spawner.spawner_setParam('active', False)
				ActiveSpawnPoint("cp_pve_vehicle_basic_3_ea_4", False)
				self.destroyedHeli += 1
			elif self.successEnterAAV == True:
				self.missionTextManager.setHelp("tut_bas_war_veh",("tut_wod_veh_lat","tut_wod_veh_tnk"))
			
		print( "self.destroyedHeli : " + str(self.destroyedHeli))

		if self.destroyedHeli == 2:			
			self.heli1Spawner.spawner_setParam('active', False)
			ActiveSpawnPoint("cp_pve_vehicle_basic_3_ea_3", False)
			self.heli2Spawner.spawner_setParam('active', False)
			ActiveSpawnPoint("cp_pve_vehicle_basic_3_ea_4", False)
			self.onSuccess()
												
	def onEnterVehicle(self, player, vehicle):
		global g_US_AAV
		global g_rusHeliID1
		global g_rusHeliID2
		global g_ourForceID0
		global g_ourForceID1
		global g_ourForceID2
		
		host.console_run( "ai.removeBotBehaviour " + str(g_ourForceID0) + " Fire")
		host.console_run( "ai.removeBotBehaviour " + str(g_ourForceID1) + " Fire")
		host.console_run( "ai.removeBotBehaviour " + str(g_ourForceID2) + " Fire")
		
		print("Player <" + str(player.index) + "> use Vehicle <" + vehicle.templateName + ">!")
		
		if player.index == 1 and vehicle.templateName.find('usaav') != -1:
			if vehicle.getID() != g_US_AAV.getID():
				host.console_run( "ai.addBotIntoVehicle 2 1 " + str(g_US_AAV.getID()))
			self.missionTextManager.setHelp("tut_veh_4_0")
			self.successEnterAAV = True
			vehicle.removeChild("ambstat_tutoarrow")

		if player.index == int(self.botID0) and vehicle.templateName.find('ahe_havoc') == -1:
			print("ai.addBotIntoVehicle 2 "+ str(player.index) + " " + str(g_rusHeliID1))
			host.console_run( "ai.addBotIntoVehicle 2 "+ str(player.index) + " " + str(g_rusHeliID1))

		if player.index == int(self.botID1) and vehicle.templateName.find('ahe_havoc') == -1:
			print("ai.addBotIntoVehicle 2 "+ str(player.index) + " " + str(g_rusHeliID2))
			host.console_run( "ai.addBotIntoVehicle 2 "+ str(player.index) + " " + str(g_rusHeliID2))


# DestroyRussianTank_Mission
	# Round 5 Mission
class DestroyRussianTank_Mission(Mission):		
	def __init__(self, parent):
		Mission.__init__(self, parent)

	def onStart(self):
		Mission.onStart(self)
		
		ActiveAllSpawnPoint(False)
		ActiveSpawnPoint("sp_pve_vehicle_basic_3_respawn", True)
		
		self.moveToCity_Mission = MoveToCity_Mission(self)
		self.moveToCity_Mission.startMission()
		
	def onStop(self):
		Mission.onStop(self)
				
	def onNotifyResult(self, subMission):
		Mission.onNotifyResult(self, subMission)
		if subMission.success:
			print("Success")
			if subMission == self.moveToCity_Mission:
				self.moveToCity_Mission.stopMission()
				self.destroyTank1WithUSTank_Mission = DestroyTank1WithUSTank_Mission(self)
				self.destroyTank1WithUSTank_Mission.startMission()
			if subMission == self.destroyTank1WithUSTank_Mission:
				self.destroyTank1WithUSTank_Mission.stopMission()
			#	self.moveToNextRussiaTank_Mission = MoveToNextRussiaTank_Mission(self)
			#	self.moveToNextRussiaTank_Mission.startMission()
			#if subMission == self.moveToNextRussiaTank_Mission:
			#	self.moveToNextRussiaTank_Mission.stopMission()
			#	self.destroyTank2WithUSTank_Mission = DestroyTank2WithUSTank_Mission(self)
			#	self.destroyTank2WithUSTank_Mission.startMission()
			#if subMission == self.destroyTank2WithUSTank_Mission:
			#	self.destroyTank2WithUSTank_Mission.stopMission()
				self.moveToJetArea_Mission = MoveToJetArea_Mission(self)
				self.moveToJetArea_Mission.startMission()
			if subMission == self.moveToJetArea_Mission:
				self.moveToJetArea_Mission.stopMission()
								
		if self.moveToCity_Mission.isSuccess() and self.destroyTank1WithUSTank_Mission.isSuccess() and self.moveToJetArea_Mission.isSuccess():
			#self.moveToNextRussiaTank_Mission.isSuccess() and self.destroyTank2WithUSTank_Mission.isSuccess() 
			print('Round 5 Missions all success!!!')
			self.onSuccess()
			
	def onSuccess(self):
		# #addScore(10)
		self.notifyResult(True)
		print('Round 5 Missions all Notify!!!')
		
	# handle onPlayerKilled
	def onPlayerKilled(self, victim, attacker, weapon, assists, object, activeItemIndex):
		#name = attacker.getName()
		#printHeader(self.__class__.__name__, name + " with " + weapon.templateName)
		if victim.isAIPlayer():
			print("Console Command : ai.removeBot 1 " + str(victim.index))			
			host.console_run( "ai.removeBot 1 " + str(victim.index))

	def onEnterVehicle(self, player, vehicle):
		
		print("Player <" + str(player.index) + "> use Vehicle <" + vehicle.templateName + ">!")
		
		if player.index == 1 and vehicle.templateName.find('ustnk_m1a2') != -1:
			vehicle.removeChild("ambstat_tutoarrow")

# MoveToCity_Mission
class MoveToCity_Mission(MoveArea_Mission):
	def __init__(self, parent):
		MoveArea_Mission.__init__(self, parent, (150.441,38.270,-56.072), 2, SOMove)
		self.setMissionText("ina_tut_mov_cp", ("CPNAME_GO_16_city"))
		self.triggered = False
		
	def onStart(self):
		MoveArea_Mission.onStart(self)

		self.missionTextManager.setHelp("tut_veh_4_1")
		
		self.enterTrigger = False
	
	def onTrigger(self, triggerId, cp, vehicle, enter, userData):
		printHeader(self.__class__.__name__)
		self.playersInVehicle = None	
		print("Vehicle : " + vehicle.templateName)
		
		if vehicle:
			self.playersInVehicle = vehicle.getOccupyingPlayers()
			for p in self.playersInVehicle:
				print("Player : " + str(p.index) + " Vehicle : " + vehicle.templateName)
				if p.index == 1 and enter == True and self.triggerId == triggerId:
					self.enterTrigger = True
					if vehicle.templateName == "usaav_m6":
						self.missionTextManager.setHelp("tut_veh_4_2")
					else:
						self.onSuccess()
								
	def onStop(self):
		Mission.onStop(self)
		
		if self.targetEffect:
			bf2.objectManager.destroyObject(self.targetEffect.getID())
		
		if self.triggerId:
			bf2.triggerManager.destroy(self.triggerId)
	
	# handle onPlayerKilled
	def onPlayerKilled(self, victim, attacker, weapon, assists, object, activeItemIndex):
		printHeader(self.__class__.__name__)
		if victim.isAIPlayer():
			print("Console Command : ai.removeBot 1 " + str(victim.index))			
			host.console_run( "ai.removeBot 1 " + str(victim.index))
	
	def onExitVehicle(self, player, vehicle):
		if self.enterTrigger and vehicle.templateName == "usaav":
			self.onSuccess()

# DestroyTank1WithUSTank_Mission
class DestroyTank1WithUSTank_Mission(Mission):
	def __init__(self, parent):
		Mission.__init__(self,parent)
		self.setMissionText("ina_tut_goi_veh", ("tut_wod_veh_tnk"))
		self.killedEnemyTankCount = 0
				
	def onStart(self):
		global g_rusTankID1
		global g_rusTankID2
		
		g_rusTankID1 = -1
		g_rusTankID2 = -1
		
		Mission.onStart(self)
		self.missionTextManager.setHelp("tut_veh_5_0")
		self.missionTextManager.issueSquadOrder(2, 1, (74.261,40.870,13.892), SOMove)
		
		bf2.gameLogic.setWorkingCombatArea("CombatArea_3_PvE_Vehicle_easy", False)
		bf2.gameLogic.setWorkingCombatArea("CombatArea_4_PvE_Vehicle_easy", True)
		
		ActiveAllSpawnPoint(False)
		ActiveSpawnPoint("cp_pve_vehicle_basic_4_respawn", True)
		
		ActiveSpawnPoint("cp_pve_vehicle_basic_4_ea_1", True)
		ActiveSpawnPoint("cp_pve_vehicle_basic_4_ea_2", True)
		
		#spawn Russia Tank
		self.tank1Spawner = GetObjectSpawner("cp_pve_vehicle_basic_4_ea_tank")
		if self.tank1Spawner:
			self.tank1Spawner.spawner_setParam('active', True)
			print("Russia Tank1 Spawner Name : " + self.tank1Spawner.getName())
			g_rusTankID1 = self.tank1Spawner.spawner_spawn(1)
		
		self.tank2Spawner = GetObjectSpawner("cp_pve_vehicle_basic_4_ea_tank_0")
		if self.tank2Spawner:
			self.tank2Spawner.spawner_setParam('active', True)
			print("Russia Tank2 Spawner Name : " + self.tank2Spawner.getName())
			g_rusTankID2 = self.tank2Spawner.spawner_spawn(1)
				
		#host.console_run( "ai.addBot 1 cp_pve_vehicle_basic_4_ea_1" )
		
		#spawn USA Tank
		self.usTankSpawner = GetObjectSpawner("cp_pve_vehicle_basic_4_tank")
		if self.usTankSpawner:
			self.usTankSpawner.spawner_setParam('active', True)
			print("USA Tank Spawner Name : " + self.usTankSpawner.getName())
			self.usTankSpawner.spawner_spawn(2)
																			
	def onStop(self):
		Mission.onStop(self)
		ActiveSpawnPoint("cp_pve_vehicle_basic_4_ea_1", False)
		ActiveSpawnPoint("cp_pve_vehicle_basic_4_ea_2", False)
		
	def onPlayerSpawn(self, player, vehicle):
		printHeader(self.__class__.__name__)
		print("player : " + player.getName() + " <" + str(player.index) + ">")
		print("vehicle : " + vehicle.templateName)
		
		if (player.getTeam() == 1):
			player.setSpottedTime()
			
		host.console_run( "ai.removeBotBehaviour " + str(player.index) + " Fire")
	
	# handle onVehicleSpawned
	def onVehicleSpawned(self, vehicle, spawner):
		global g_US_TANK
		global g_rusTankID1
		global g_rusTankID2
			
		printHeader(self.__class__.__name__)
		
		if vehicle.templateName == "ustnk_m1a2":
			print("USA Tank ID : " + str(vehicle.getID()))
			vehicle.addChild("ambstat_tutoarrow")
			g_US_TANK = vehicle
		
		if vehicle.templateName == "rutnk_t90":
			print("Russia Tank ID : " + str(vehicle.getID()))
			vehicle.addChild("ambstat_tutoarrow")
						
			if g_rusTankID1 == -1:
				g_rusTankID1 = int(vehicle.getID())
				self.tank1BotID = host.console_run( "ai.addBot 1 cp_pve_vehicle_basic_4_ea_1" )
			elif g_rusTankID2 == -1:
				g_rusTankID2 = int(vehicle.getID())
				self.tank2BotID = host.console_run( "ai.addBot 1 cp_pve_vehicle_basic_4_ea_2" )
	
	# handle onPlayerKilled
	def onPlayerKilled(self, victim, attacker, weapon, assists, object, activeItemIndex):
		#name = attacker.getName()
		#printHeader(self.__class__.__name__, name + " with " + weapon.templateName)
		if victim.isAIPlayer():
			print("Console Command : ai.removeBot 1 " + str(victim.index))			
			host.console_run( "ai.removeBot 1 " + str(victim.index))
				
	# handle onVehicleDestroyedWithWeapon
	def onVehicleDestroyedWithWeapon(self, object, attacker, weapon):
		global g_rusTankID1
		global g_rusTankID2
		global g_US_TANK
		
		printHeader(self.__class__.__name__)
		self.destroyedObj = str(object.getID())
		print( "Tank 1 ID : " + str(g_rusTankID1) + ":" )
		print( "Destroyed Object ID : " + self.destroyedObj + ":")
				
		if self.destroyedObj == str(g_rusTankID1):
			g_rusTankID1 = -1
			if weapon.templateName == 'ustnk_m1a2_barrel':
				g_rusTankID1 = 0
				self.tank1Spawner.spawner_setParam('active', False)
				object.removeChild("ambstat_tutoarrow")
				self.killedEnemyTankCount += 1
			else:
				self.missionTextManager.setHelp("tut_bas_war_veh",("tut_wod_veh_lat","tut_wod_veh_tnk"))
		
		elif self.destroyedObj == str(g_rusTankID2):
			g_rusTankID2 = -1
			if weapon.templateName == 'ustnk_m1a2_barrel':
				g_rusTankID2 = 0
				self.tank2Spawner.spawner_setParam('active', False)
				object.removeChild("ambstat_tutoarrow")
				self.killedEnemyTankCount += 1
			else:
				self.missionTextManager.setHelp("tut_bas_war_veh",("tut_wod_veh_lat","tut_wod_veh_tnk"))
		elif self.destroyedObj == str(g_US_TANK.getID()):
                        g_US_TANK = None
                        
		if self.killedEnemyTankCount == 2:
			self.onSuccess()
						
	
	def onEnterVehicle(self, player, vehicle):
		global g_US_AAV
		global g_US_TANK
		
		print("Player <" + str(player.index) + "> use Vehicle <" + vehicle.templateName + ">!")
			
		if player.index == 1 and vehicle.templateName.lower().find('ustnk_m1a2') != -1:		
			if g_US_AAV:
				g_US_AAV.setDamage(50)
			if vehicle.getID() != g_US_TANK.getID():
			  	host.console_run( "ai.addBotIntoVehicle 2 1 " + str(g_US_TANK.getID()))
		
# MoveToNextRussiaTank_Mission
class MoveToNextRussiaTank_Mission(MoveArea_Mission):
	def __init__(self, parent):
		MoveArea_Mission.__init__(self, parent, (102.543,38.271,-24.206), 1, SOMove)
		
	def onStart(self):
		MoveArea_Mission.onStart(self)

		self.missionTextManager.setHelp("tut_bas_mov_tac")

	def onTrigger(self, triggerId, cp, vehicle, enter, userData):
		printHeader(self.__class__.__name__)
		if vehicle.templateName == 'ustnk_m1a2':
			if enter == True and self.triggerId == triggerId:
				bf2.triggerManager.destroy(self.triggerId)
				self.onSuccess()
		else:
			printHeader('You must move to this area with US_TANK')
	
	# handle onVehicleSpawned
	def onVehicleSpawned(self, vehicle, spawner):
		global g_US_TANK
	
		printHeader(self.__class__.__name__)
				
		if vehicle.templateName == "ustnk_m1a2":
			print("USA Tank ID : " + str(vehicle.getID()))
			vehicle.addChild("ambstat_tutoarrow")
			g_US_TANK = vehicle
			
	def onEnterVehicle(self, player, vehicle):
		global g_US_TANK
		global g_ourForceID0
		global g_ourForceID1
		global g_ourForceID2
		
		host.console_run( "ai.removeBotBehaviour " + str(g_ourForceID0) + " Fire")
		host.console_run( "ai.removeBotBehaviour " + str(g_ourForceID1) + " Fire")
		host.console_run( "ai.removeBotBehaviour " + str(g_ourForceID2) + " Fire")
		
		print("Player <" + str(player.index) + "> use Vehicle <" + vehicle.templateName + ">!")
			
		if player.index == 1 and vehicle.templateName.find('ustnk_m1a2') != -1:		
			if vehicle.getID() != g_US_TANK.getID():
			 	host.console_run( "ai.addBotIntoVehicle 2 1 " + str(g_US_TANK.getID()))
	
	# handle onPlayerKilled
	def onPlayerKilled(self, victim, attacker, weapon, assists, object, activeItemIndex):
		printHeader(self.__class__.__name__)
		if victim.isAIPlayer():
			print("Console Command : ai.removeBot 1 " + str(victim.index))			
			host.console_run( "ai.removeBot 1 " + str(victim.index))									
											
# DestroyTank2WithUSTank_Mission
class DestroyTank2WithUSTank_Mission(Mission):
	def __init__(self, parent):
		Mission.__init__(self,parent)
		self.setMissionText("ina_tut_kil_veh", ("tut_wod_veh_tnk","tut_wod_veh_tnk"))
		self.usTank = None
		self.usTankID = 0
		self.tank1 = None
		self.tank1ID = 0
				
	def onStart(self):
		Mission.onStart(self)
		self.missionTextManager.setHelp("tut_veh_5_1")
		
		self.tank1Spawner = GetObjectSpawner("cp_pve_vehicle_basic_4_ea_tank_0")
		if self.tank1Spawner:
			self.tank1Spawner.spawner_setParam('active', True)
			print("Russia Tank Spawner Name : " + self.tank1Spawner.getName())
			self.tank1ID = self.tank1Spawner.spawner_spawn(1)
				
		ActiveSpawnPoint("cp_pve_vehicle_basic_4_ea_2", True)
		host.console_run( "ai.addBot 1 cp_pve_vehicle_basic_4_ea_2" )
																					
	def onStop(self):
		global g_US_TANK
		
		Mission.onStop(self)
		ActiveSpawnPoint("cp_pve_vehicle_basic_4_ea_2", False)
							
	def onPlayerSpawn(self, player, vehicle):
		printHeader(self.__class__.__name__)
		print("player : " + player.getName() + " <" + str(player.index) + ">")
		print("vehicle : " + vehicle.templateName)
		
		if (player.getTeam() == 1):
			player.setSpottedTime()
			
		host.console_run( "ai.removeBotBehaviour " + str(player.index) + " Fire")
	
	# handle onVehicleSpawned
	def onVehicleSpawned(self, vehicle, spawner):
		global g_US_TANK
		printHeader(self.__class__.__name__)
		
		if vehicle.templateName == "rutnk_t90":
			print("Russia Tank ID : " + str(vehicle.getID()))
			vehicle.addChild("ambstat_tutoarrow")
						
			if int(vehicle.getID()) == int(self.tank1ID):
				self.tank1 = vehicle
								
		if vehicle.templateName == "ustnk_m1a2":
			print("USA Tank ID : " + str(vehicle.getID()))
			vehicle.addChild("ambstat_tutoarrow")
			g_US_TANK = vehicle
			
	def onEnterVehicle(self, player, vehicle):
		global g_US_TANK
		global g_ourForceID0
		global g_ourForceID1
		global g_ourForceID2
		
		host.console_run( "ai.removeBotBehaviour " + str(g_ourForceID0) + " Fire")
		host.console_run( "ai.removeBotBehaviour " + str(g_ourForceID1) + " Fire")
		host.console_run( "ai.removeBotBehaviour " + str(g_ourForceID2) + " Fire")
		
		print("Player <" + str(player.index) + "> use Vehicle <" + vehicle.templateName + ">!")
			
		if player.index == 1 and vehicle.templateName.find('ustnk_m1a2') != -1:		
			if vehicle.getID() != g_US_TANK.getID():
			 	host.console_run( "ai.addBotIntoVehicle 2 1 " + str(g_US_TANK.getID()))
				
	# handle onPlayerKilled
	def onPlayerKilled(self, victim, attacker, weapon, assists, object, activeItemIndex):
		#name = attacker.getName()
		#printHeader(self.__class__.__name__, name + " with " + weapon.templateName)
		if victim.isAIPlayer():
			print("Console Command : ai.removeBot 1 " + str(victim.index))			
			host.console_run( "ai.removeBot 1 " + str(victim.index))
				
	# handle onVehicleDestroyedWithWeapon
	def onVehicleDestroyedWithWeapon(self, object, attacker, weapon):
		printHeader(self.__class__.__name__)
		self.destroyedObj = str(object.getID())
		print( "Tank 1 ID : " + str(self.tank1ID) + ":" )
		print( "Destroyed Object ID : " + self.destroyedObj + ":")
		
		if self.destroyedObj == str(self.tank1ID):
			self.tank1Spawner.spawner_setParam('active', False)
			object.removeChild("ambstat_tutoarrow")
			self.onSuccess()			

# MoveToJetArea_Mission
class MoveToJetArea_Mission(MoveArea_Mission):
	def __init__(self, parent):
		MoveArea_Mission.__init__(self, parent, (74.261,40.870,13.892), 1, SOMove)
		#self.setMissionText("ina_tut_get_veh", ("tut_wod_veh_lmg"))
		#self.setMissionText("ina_tut_mov_tac")
				
	def onStart(self):
		print('MoveToJetArea_Mission Start!!')
		MoveArea_Mission.onStart(self)

		self.missionTextManager.setHelp("tut_bas_mov_tac")

	# handle onPlayerKilled
	def onPlayerKilled(self, victim, attacker, weapon, assists, object, activeItemIndex):
		if victim.isAIPlayer():
			print("Console Command : ai.removeBot 1 " + str(victim.index))			
			host.console_run( "ai.removeBot 1 " + str(victim.index))
	
	def onTrigger(self, triggerId, cp, vehicle, enter, userData):
		printHeader(self.__class__.__name__)
		self.playersInVehicle = None	
		print("Vehicle : " + vehicle.templateName)
		
		if vehicle:
			self.playersInVehicle = vehicle.getOccupyingPlayers()
			for p in self.playersInVehicle:
				print("Player : " + str(p.index) + " Vehicle : " + vehicle.templateName)
				if p.index == 1 and enter == True and self.triggerId == triggerId:
					self.onSuccess()

	# handle onVehicleSpawned
	def onVehicleSpawned(self, vehicle, spawner):
		global g_US_TANK
		printHeader(self.__class__.__name__)
		
		if vehicle.templateName == "ustnk_m1a2":
			print("USA Tank ID : " + str(vehicle.getID()))
			vehicle.addChild("ambstat_tutoarrow")
			g_US_TANK = vehicle
	
	# handle onPlayerKilled
	def onPlayerKilled(self, victim, attacker, weapon, assists, object, activeItemIndex):
		#name = attacker.getName()
		#printHeader(self.__class__.__name__, name + " with " + weapon.templateName)
		if victim.isAIPlayer():
			print("Console Command : ai.removeBot 1 " + str(victim.index))			
			host.console_run( "ai.removeBot 1 " + str(victim.index))
			
# DestroyJet_Mission
	# Round 6 Mission
class DestroyJet_Mission(Mission):		
	def __init__(self, parent):
		Mission.__init__(self, parent)

	def onStart(self):
		Mission.onStart(self)
		
		ActiveAllSpawnPoint(False)
		ActiveSpawnPoint("cp_pve_vehicle_basic_5_respawn", True)
				
		self.moveToLadder1_Mission = MoveToLadder1_Mission(self)
		self.moveToLadder1_Mission.startMission()
		
	def onStop(self):
		Mission.onStop(self)
				
	def onNotifyResult(self, subMission):
		Mission.onNotifyResult(self, subMission)
		if subMission.success:
			print("Success")
			if subMission == self.moveToLadder1_Mission:
				self.moveToLadder1_Mission.stopMission()
				self.moveToLadder2_Mission = MoveToLadder2_Mission(self)
				self.moveToLadder2_Mission.startMission()
			if subMission == self.moveToLadder2_Mission:
				self.moveToLadder2_Mission.stopMission()
				self.moveToLadder3_Mission = MoveToLadder3_Mission(self)
				self.moveToLadder3_Mission.startMission()
			if subMission == self.moveToLadder3_Mission:
				self.moveToLadder3_Mission.stopMission()
				self.useUSAAS_Stinger_Mission = UseUSAAS_Stinger_Mission(self)
				self.useUSAAS_Stinger_Mission.startMission()
			if subMission == self.useUSAAS_Stinger_Mission:
				self.useUSAAS_Stinger_Mission.stopMission()
				self.destroyJetWithAAS_Mission = DestroyJetWithAAS_Mission(self)
				self.destroyJetWithAAS_Mission.startMission()
			if subMission == self.destroyJetWithAAS_Mission:
				self.destroyJetWithAAS_Mission.stopMission()
				
		if self.moveToLadder1_Mission.isSuccess() and self.moveToLadder2_Mission.isSuccess() and self.moveToLadder3_Mission.isSuccess() and self.useUSAAS_Stinger_Mission.isSuccess() and self.destroyJetWithAAS_Mission.isSuccess():
			self.onSuccess()
			
	def onSuccess(self):
		# #addScore(10)
		self.notifyResult(True)
		
# MoveToLadder1_Mission
class MoveToLadder1_Mission(MoveArea_Mission):
	def __init__(self, parent):
		MoveArea_Mission.__init__(self, parent, (69.086,40.870,31.444), 2, SOMove)
		#self.setMissionText("ina_tut_get_veh", ("tut_wod_veh_lmg"))
		#self.setMissionText("ina_tut_mov_tac")
		self.triggered = False
		
	def onStart(self):
		MoveArea_Mission.onStart(self)
		self.missionTextManager.setHelp("tut_veh_5_2")
		
		bf2.gameLogic.setWorkingCombatArea("CombatArea_5_PvE_Vehicle_easy", True)
		bf2.gameLogic.setWorkingCombatArea("CombatArea_1_PvE_Vehicle_easy", False)
		#bf2.gameLogic.setWorkingCombatArea("CombatArea_2_PvE_Vehicle_easy", False)
		bf2.gameLogic.setWorkingCombatArea("CombatArea_3_PvE_Vehicle_easy", False)
		bf2.gameLogic.setWorkingCombatArea("CombatArea_4_PvE_Vehicle_easy", False)
	
	def onTrigger(self, triggerId, cp, vehicle, enter, userData):
		global g_US_TANK
	
		printHeader(self.__class__.__name__)
		self.playersInVehicle = None	
		print("Vehicle : " + vehicle.templateName)
		
		if vehicle:
			self.playersInVehicle = vehicle.getOccupyingPlayers()
			for p in self.playersInVehicle:
				print("Player : " + str(p.index) + " Vehicle : " + vehicle.templateName)
				if p.index == 1 and enter == True and self.triggerId == triggerId:
					if g_US_TANK:
						g_US_TANK.setDamage(50)
					self.onSuccess()
								
	def onStop(self):
		Mission.onStop(self)
		
		if self.targetEffect:
			bf2.objectManager.destroyObject(self.targetEffect.getID())
		
		if self.triggerId:
			bf2.triggerManager.destroy(self.triggerId)
	
	# handle onPlayerKilled
	def onPlayerKilled(self, victim, attacker, weapon, assists, object, activeItemIndex):
		printHeader(self.__class__.__name__)
		if victim.isAIPlayer():
			print("Console Command : ai.removeBot 1 " + str(victim.index))			
			host.console_run( "ai.removeBot 1 " + str(victim.index))
	
	def onExitVehicle(self, player, vehicle):	
		printHeader(self.__class__.__name__)
		self.missionTextManager.issueSquadOrder(2, 1, (69.086,40.870,31.444), SOMove)
		

# MoveToLadder2_Mission
class MoveToLadder2_Mission(MoveArea_Mission):
	def __init__(self, parent):
		MoveArea_Mission.__init__(self, parent, (74.962,53.716,28.824), 2, SOMove)
		#self.setMissionText("ina_tut_get_veh", ("tut_wod_veh_lmg"))
		#self.setMissionText("ina_tut_mov_tac")
		self.triggered = False
		
	def onStart(self):
		global g_rusJetID
		
		MoveArea_Mission.onStart(self)
		
		self.missionTextManager.setHelp("tut_veh_5_3")
		
		self.jetSpawner = GetObjectSpawner("cp_pve_vehicle_basic_5_ea_jet")
		if self.jetSpawner:
			self.jetSpawner.spawner_setParam('active', True)
			print("Russia Jet Spawner Name : " + self.jetSpawner.getName())
			g_rusJetID = self.jetSpawner.spawner_spawn(1)
		
		ActiveSpawnPoint("cp_pve_vehicle_basic_5_ea_1", True)
	
	def onTrigger(self, triggerId, cp, vehicle, enter, userData):
		printHeader(self.__class__.__name__)
		self.playersInVehicle = None	
		print("Vehicle : " + vehicle.templateName)
		
		if vehicle:
			self.playersInVehicle = vehicle.getOccupyingPlayers()
			for p in self.playersInVehicle:
				print("Player : " + str(p.index) + " Vehicle : " + vehicle.templateName)
				if p.index == 1 and enter == True and self.triggerId == triggerId:
					self.onSuccess()
								
	def onStop(self):
		Mission.onStop(self)
		
		if self.targetEffect:
			bf2.objectManager.destroyObject(self.targetEffect.getID())
		
		if self.triggerId:
			bf2.triggerManager.destroy(self.triggerId)

	def onPlayerSpawn(self, player, vehicle):
		printHeader(self.__class__.__name__)
		print("player : " + player.getName() + " <" + str(player.index) + ">")
		print("vehicle : " + vehicle.templateName)
		
		if (player.getTeam() == 1):
			player.setSpottedTime()
			
		host.console_run( "ai.removeBotBehaviour " + str(player.index) + " Fire")
		host.console_run( "ai.removeBotBehaviour " + str(player.index) + " Avoide")
		host.console_run( "ai.botSetWaypoints_Patrol3d "+str(player.index)+" 150.0 3 -63.664,150.000,158.410 174.296,160.000,-113.592 283.996,150.000,143.977" )
	
	def onEnterVehicle(self, player, vehicle):
		printHeader(self.__class__.__name__)
		if (player.index != 1):
			host.console_run( "ai.removeBotBehaviour " + str(player.index) + " Fire")
			 	
	# handle onPlayerKilled
	def onPlayerKilled(self, victim, attacker, weapon, assists, object, activeItemIndex):
		printHeader(self.__class__.__name__)
		#if victim.isAIPlayer():
			#print("Console Command : ai.removeBot 1 " + str(victim.index))			
			#host.console_run( "ai.removeBot 1 " + str(victim.index))
	
	# handle onVehicleSpawned
	def onVehicleSpawned(self, vehicle, spawner):
		printHeader(self.__class__.__name__)
		
		if vehicle.templateName == "ruair_mig29":
			print("Russia Jet ID : " + str(vehicle.getID()))
			vehicle.addChild("ambstat_tutoarrow")
			self.rusBotID = host.console_run( "ai.addBot 1 cp_pve_vehicle_basic_5_ea_1" )

# MoveToLadder3_Mission
class MoveToLadder3_Mission(MoveArea_Mission):
	def __init__(self, parent):
		MoveArea_Mission.__init__(self, parent, (85.961,53.716,27.867), 2, SOMove)
		#self.setMissionText("ina_tut_get_veh", ("tut_wod_veh_lmg"))
		#self.setMissionText("ina_tut_mov_tac")
		self.triggered = False
		
	def onStart(self):
		MoveArea_Mission.onStart(self)
		self.missionTextManager.setHelp("tut_veh_5_3")
	
	def onTrigger(self, triggerId, cp, vehicle, enter, userData):
		printHeader(self.__class__.__name__)
		self.playersInVehicle = None	
		print("Vehicle : " + vehicle.templateName)
		
		if vehicle:
			self.playersInVehicle = vehicle.getOccupyingPlayers()
			for p in self.playersInVehicle:
				print("Player : " + str(p.index) + " Vehicle : " + vehicle.templateName)
				if p.index == 1 and enter == True and self.triggerId == triggerId:
					self.onSuccess()
								
	def onStop(self):
		Mission.onStop(self)
		
		if self.targetEffect:
			bf2.objectManager.destroyObject(self.targetEffect.getID())
		
		if self.triggerId:
			bf2.triggerManager.destroy(self.triggerId)
	
	# handle onPlayerKilled
	def onPlayerKilled(self, victim, attacker, weapon, assists, object, activeItemIndex):
		printHeader(self.__class__.__name__)
		if victim.isAIPlayer():
			print("Console Command : ai.removeBot 1 " + str(victim.index))			
			host.console_run( "ai.removeBot 1 " + str(victim.index))
			
# UseUSAAS_Stinger_Mission
class UseUSAAS_Stinger_Mission(Mission):
	def __init__(self, parent):
		Mission.__init__(self,parent)
		self.setMissionText("ina_tut_get_veh", ("tut_wod_veh_laa"))
		self.pos = (86.035,57.596,24.121)
		
	def onStart(self):
		Mission.onStart(self)
		self.missionTextManager.setHelp("tut_veh_5_4")
		
		self.targetEffect = bf2.objectManager.spawnObject("ambstat_tutoarrow", self.pos)
							
	def onStop(self):
		Mission.onStop(self)

		if self.targetEffect:
			bf2.objectManager.destroyObject(self.targetEffect.getID())
			
	def onEnterVehicle(self, player, vehicle):
		if vehicle.templateName == 'usaas_stinger':
			setIndentHeader()
			print("player use usaas_stinger")
			self.onSuccess()		

# DestroyJetWithAAS_Mission
class DestroyJetWithAAS_Mission(Mission):
	def __init__(self, parent):
		Mission.__init__(self,parent)
		self.setMissionText("ina_tut_kil_veh", ("tut_wod_veh_laa","tut_wod_veh_air"))
		self.jet = None
		self.jetID = 0
		self.rusBotID = 0
				
	def onStart(self):
		Mission.onStart(self)
		self.missionTextManager.setHelp("tut_veh_6_0")
							
		self.jetSpawner = GetObjectSpawner("cp_pve_vehicle_basic_5_ea_jet")
		
		ActiveAllSpawnPoint(False)
		ActiveSpawnPoint("cp_pve_vehicle_basic_5_respawn", True)
		ActiveSpawnPoint("cp_pve_vehicle_basic_5_ea_1", True)
																							
	def onStop(self):
		Mission.onStop(self)
		ActiveSpawnPoint("cp_pve_vehicle_basic_5_ea_1", False)
										
	# handle onPlayerKilled
	def onPlayerKilled(self, victim, attacker, weapon, assists, object, activeItemIndex):
		#name = attacker.getName()
		#printHeader(self.__class__.__name__, name + " with " + weapon.templateName)
		if victim.isAIPlayer():
			print("Console Command : ai.removeBot 1 " + str(victim.index))			
			host.console_run( "ai.removeBot 1 " + str(victim.index))
				
	# handle onVehicleDestroyedWithWeapon
	def onVehicleDestroyedWithWeapon(self, object, attacker, weapon):
		global g_rusJetID
		
		printHeader(self.__class__.__name__)
		self.destroyedObj = str(object.getID())
		print( "Jet ID : " + str(g_rusJetID) + ":" )
		print( "Destroyed Object ID : " + self.destroyedObj + ":")
		
		if self.destroyedObj == str(g_rusJetID):
			self.jetSpawner.spawner_setParam('active', False)
			object.removeChild("ambstat_tutoarrow")
			self.onSuccess()

# handle onMissionPickupKit
def onMissionPickupKit(player, item):
	setIndentHeader()
	print("onMissionPickupKit " + item.templateName)
	for activeMission in activeMissions:
		activeMission.onPickupKit(player, item)

# handle onMissionVehicleSpawned
def onMissionVehicleSpawned(vehicle, spawner):
	setIndentHeader()
	print("onMissionVehicleSpawned")
	for activeMission in activeMissions:
		activeMission.onVehicleSpawned(vehicle, spawner)

# handle onMissionVehicleDestroyedWithWeapon
def onMissionVehicleDestroyedWithWeapon(object, attacker, weapon):
	setIndentHeader()
	print("onMissionVehicleDestroyedWithWeapon")
	for activeMission in activeMissions:
		activeMission.onVehicleDestroyedWithWeapon(object, attacker, weapon)
	
# handle onMissionVehicleFullRepaired
def onMissionVehicleFullRepaired(object, attPlayer):
	setIndentHeader()
	#print("onMissionVehicleFullRepaired")
	for activeMission in activeMissions:
		activeMission.onVehicleFullRepaired(object, attPlayer)

# handle onMissionTrigger
def onMissionTrigger(triggerId, cp, vehicle, enter, userData):
	setIndentHeader()
	print("onMissionTrigger")
	for activeMission in activeMissions:
		activeMission.onTrigger(triggerId, cp, vehicle, enter, userData)

# handle onMissionPlayerDeath
def onMissionPlayerDeath(victim):
	setIndentHeader()
	print("onMissionPlayerDeath")
	for activeMission in activeMissions:
		activeMission.onPlayerDeath(victim)

# handle onMissionPlayerKilled
def onMissionPlayerKilled(victim, attacker, weapon, assists, object, activeItemIndex):
	setIndentHeader()
	print("onMissionPlayerKilled")
	for activeMission in activeMissions:
		activeMission.onPlayerKilled(victim, attacker, weapon, assists, object, activeItemIndex)

# handle onMissionCPStatusChange
def onMissionCPStatusChange(cp, top):
	setIndentHeader()
	print("onMissionCPStatusChange")
	for activeMission in activeMissions:
		activeMission.onCPStatusChange(cp, top)

# handle onMissionPlayerSpawn
def onMissionPlayerSpawn(player, vehicle):
	setIndentHeader()
	print("onMissionPlayerSpawn")
	for activeMission in activeMissions:
		activeMission.onPlayerSpawn(player, vehicle)

# handle onMissionEnterVehicle
def onMissionEnterVehicle(player, vehicle):
	setIndentHeader()
	print("onMissionEnterVehicle")
	for activeMission in activeMissions:
		activeMission.onEnterVehicle(player, vehicle)

# handle onMissionExitVehicle
def onMissionExitVehicle(player, vehicle):
	setIndentHeader()
	print("onMissionExitVehicle")
	for activeMission in activeMissions:
		activeMission.onExitVehicle(player, vehicle)

# ActiveAllSpawnPoint
def ActiveAllSpawnPoint(active):
	global g_allSpawnPoints
	for spawnPoint in g_allSpawnPoints:
		spawnPoint.spawnPoint_setParam('active', active)

# ActiveSpawnPoint
def ActiveSpawnPoint(spawnPointName, active):
	global g_allSpawnPoints
	for spawnPoint in g_allSpawnPoints:
		if spawnPoint.getName() == spawnPointName:
			spawnPoint.spawnPoint_setParam('active', active)
			
def GetObjectSpawner(objectSpawnerName):
	global g_allObjectSpawners
	for spawner in g_allObjectSpawners:
		spawnerName = spawner.getName().lower()
		if spawnerName == objectSpawnerName.lower():
			return spawner
	return None

def GetObjectSpawnerPosition(objectSpawnerName):
        spawner = GetObjectSpawner(objectSpawnerName)
        return spawner.getPosition()


def GetMissionPointPosition(missionPointName):
	global g_allMissionPoints
	for missionPoint in g_allMissionPoints:
		if missionPoint.getName() == missionPointName:
			return missionPoint.getPosition()
	return None

# ShowIngameMissionInfo
def ShowIngameMissionInfo(text, show):
	bf2.gameLogic.sendInGameMissionInfoToFE(show, text)

# SetSpawnPoint
def SetSpawnPoint(playerId, spawnPointName):
	pass
	
# handle onMissionWeaponOverHeated
def onMissionWeaponOverHeated():
	setIndentHeader()
	print("onMissionWeaponOverHeated")
	for activeMission in activeMissions:
		activeMission.onWeaponOverHeated()

# handle onMissionShowNeedRefillAmmoMessage
def onMissionShowNeedRefillAmmoMessage(showMessage):
        for activeMission in activeMissions:
                activeMission.onShowNeedRefillAmmoMessage(showMessage)

# handle onMissionShowWeaponOverHeatMessage
def onMissionShowWeaponOverHeatMessage(showMessage):
        for activeMission in activeMissions:
                activeMission.onShowWeaponOverHeatMessage(showMessage)
