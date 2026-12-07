# coop

TAKEOVERTYPE_CAPTURE = 1
TAKEOVERTYPE_NEUTRALIZE = 2

Top = 0
Middle = 1
Bottom = 2

EID_MISSION_PROGRESS = 48

MPT_CONQUER = 0
MPT_COMPLETE = 1
MPT_KILL_DEFENDER = 2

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

class PVEState:
	def __init__(self):
		self.aas = [0,0,0,0,0,0]
		self.botPlayer = [None, None, None, None, None, None]
		self.kill = 0
		self.death = 0

g_step = 0
g_controlPoints = [] # cache, as this map won't change
g_missionObjectSpawners = [] # cache, as this map won't change
g_heliID = 0
g_team = 0
g_enemyTeam = 0
g_firstEnter = 1
g_pveState = PVEState()
g_firstSpawn = 1
g_messageTimer = None

def init():
	# events hook
	global g_step, g_controlPoints, g_missionObjectSpawners, g_heliID, g_team, g_enemyTeam
	global g_firstEnter, g_pveState, g_firstSpawn, g_messageTimer
	if g_messageTimer is not None:
		g_messageTimer.destroy()
		g_messageTimer = None
	g_step = 0
	g_controlPoints = []
	g_missionObjectSpawners = []
	g_heliID = 0
	g_team = 2
	g_enemyTeam = 1
	g_firstEnter = 1
	g_pveState = PVEState()
	g_firstSpawn = 1
	if g_debug: print "gpm_pve_air_normal init()"
	host.registerGameStatusHandler(onGameStatusChanged)
	if host.sgl_getIsAIGame() == 1:
		host.sh_setEnableCommander(1)
	else:
		host.sh_setEnableCommander(1)
		
	host.registerHandler('TimeLimitReached', onTimeLimitReached, 1)
	host.registerHandler('VehicleSpawn', onVehicleSpawned)

	print "gpm_pve_air_normal initialized"


def deinit():
	global g_controlPoints, g_messageTimer

	if g_debug: print "gpm_pve_air_normal deinit()"
	if g_messageTimer is not None:
		g_messageTimer.destroy()
		g_messageTimer = None
	bf2.triggerManager.destroyAllTriggers()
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

	if g_debug: print "gpm_pve_air_normal.py uninitialized"



def _ensureTrainingLocalTeam():
	global g_team, g_enemyTeam
	for p in bf2.playerManager.getPlayers():
		if not p.isAIPlayer():
			if p.getTeam() != 2:
				p.setTeam(2)
			break
	g_team = 2
	g_enemyTeam = 1

def onGameStatusChanged(status):
	global g_controlPoints
	global g_team
	global g_enemyTeam
	global g_pveState
	global g_missionObjectSpawners

	if g_debug: print "onGameStatusChanged - ", status
	if status == bf2.GameStatus.Playing: 

		# add control point triggers
		g_controlPoints = bf2.objectManager.getObjectsOfType('dice.hfe.world.ObjectTemplate.ControlPoint')
		for obj in g_controlPoints:
			radius = float(obj.getTemplateProperty('radius'))
			isHemi = int(obj.cp_getParam('isHemisphere'))
			if isHemi != 0:
				id = bf2.triggerManager.createHemiSphericalTrigger(obj, onCPTrigger, '<<PCO>>', radius, (1, 2, 3))
			else:
				id = bf2.triggerManager.createRadiusTrigger(obj, onCPTrigger, '<<PCO>>', radius, (1, 2, 3))			
			obj.triggerId = id
			obj.lastAttackingTeam = 0
			if obj.cp_getParam('team') > 0:
				obj.flagPosition = Top
			else:
				obj.flagPosition = Bottom

		if g_debug: print "object spawner list"
		allSpawners = bf2.objectManager.getObjectsOfType('dice.hfe.world.ObjectTemplate.ObjectSpawner')
		for spawner in allSpawners:
			spawnerName = spawner.getName()
			if spawnerName.find( "pve_air" ) == 0:
				if g_debug: print spawnerName
				g_missionObjectSpawners.append( spawner )

		if g_debug: print "End Spawner list"

		_ensureTrainingLocalTeam()

		disableAllCP()


		g_pveState.aas[0] = spawnObject( "pve_air_02_01_aas", g_enemyTeam )
		g_pveState.aas[1] = spawnObject( "pve_air_02_02_aas", g_enemyTeam )
		g_pveState.aas[2] = spawnObject( "pve_air_02_03_aas", g_enemyTeam )
		g_pveState.aas[3] = spawnObject( "pve_air_02_04_aas", g_enemyTeam )
		g_pveState.aas[4] = spawnObject( "pve_air_02_05_aas", g_enemyTeam )
		g_pveState.aas[5] = spawnObject( "pve_air_02_06_aas", g_enemyTeam )


		StartCP = getCPFromName( 'pve_air_02_00' )
		StartCP.cp_setParam( 'visible', 1 )
		StartCP.cp_setParam( 'team', g_team )
		StartCP.cp_setParam( 'flag', g_team )
		StartCP.flagPosition = Top


		host.registerHandler('ControlPointChangedOwner', onCPStatusChange)
		host.registerHandler('TicketLimitReached', onTicketLimitReached)

		# player events
		host.registerHandler('PlayerDeath', onPlayerDeathCQ)
		host.registerHandler('PlayerKilled', onPlayerKilledCQ)
		host.registerHandler('PlayerRevived', onPlayerRevived)
		host.registerHandler('PlayerSpawn', onPlayerSpawn)
		host.registerHandler('EnterVehicle', onEnterVehicle)
		host.registerHandler('ExitVehicle', onExitVehicle)

		if g_debug: print "pve_air_normal gamemode initialized."

	elif status == bf2.GameStatus.Ending:
		if g_debug: print "Ending"

	elif status == bf2.GameStatus.StartCountDown:
		if g_debug: print "Execute( gameLogic.useTicketRule 0 )"
		host.console_run( "gameLogic.useTicketRule 0" )
		if g_debug: print "Execute( aiSettings.setAutoSpawnBots 0 )"
		host.console_run( "aiSettings.setAutoSpawnBots 0" )
		_ensureTrainingLocalTeam()

	else:
		bf2.triggerManager.destroyAllTriggers()
		g_controlPoints = []



def calcStartTickets(mapDefaultTickets):
	return int(mapDefaultTickets * (bf2.serverSettings.getTicketRatio() / 100.0))
	

def onTimeLimitReached(value):
	global g_enemyTeam
	global g_pveState

	if g_debug: print "Timeout ", g_pveState.kill, " ", g_pveState.death
	host.sgl_setPveResult( g_pveState.kill, g_pveState.death )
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
	for obj in g_controlPoints:
		team = obj.cp_getParam('team')
		if team == 1:
			areaValueTeam1 += obj.cp_getParam('areaValue', team)
			totalAreaValue += areaValueTeam1
			numCpsTeam1 += 1
		elif team == 2:
			areaValueTeam2 += obj.cp_getParam('areaValue', team)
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



def onVehicleSpawned( vehicle, spawner ):
	global g_heliID

	if g_debug: print 'vehicle is spawned. type : ', vehicle.templateName
	if( vehicle.templateName == "usair_f18" ):
		g_heliID = vehicle.getID()
	elif( vehicle.templateName == "ruair_mig29" ):
		g_heliID = vehicle.getID()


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
	global g_step
	global g_team
	global g_pveState

	if g_debug: print "onCPTrigger ", triggerId, " ", enter

	if not cp.isValid(): return
	
	if vehicle:
		if vehicle.getParent():
			return
		if vehicle.templateName != "usair_f18" and vehicle.templateName != "ruair_mig29":
			return
		
	if g_debug: print "CP Name ", cp.cp_getParam('name')

	# can this cp be captured at all?
	if cp.cp_getParam('unableToChangeTeam') != 0:
		return

	playersInVehicle = None	
	if vehicle:
		playersInVehicle = vehicle.getOccupyingPlayers()
	
	if playersInVehicle and playersInVehicle[0].getTeam() == g_team:
		if enter:
			if g_step == 0:
				if g_debug: print "Step - ", g_step
				if cp.cp_getParam('name') == 'pve_air_02_01':
					host.sendEventToFE( EID_MISSION_PROGRESS, MPT_CONQUER, g_step )	# 48 - FEEIDMissionProgress, 0 - MPT_CONQUER
					clearMission('pve_air_02_01')
					newMission('pve_air_02_02')
					g_step = 1
					host.sgl_repairVehicle( vehicle.getID(), 100 )
					host.sgl_reammoVehicle( vehicle.getID(), 100 )
					if g_debug: print "Go to next mission"
			elif g_step == 1:
				if g_debug: print "Step - ", g_step
				if cp.cp_getParam('name') == 'pve_air_02_02':
					host.sendEventToFE( EID_MISSION_PROGRESS, MPT_CONQUER, g_step )
					clearMission('pve_air_02_02')
					newMission('pve_air_02_03')
					g_step = 2
					host.sgl_repairVehicle( vehicle.getID(), 100 )
					host.sgl_reammoVehicle( vehicle.getID(), 100 )
					if g_debug: print "Go to next mission"
			elif g_step == 2:
				if g_debug: print "Step - ", g_step
				if cp.cp_getParam('name') == 'pve_air_02_03':
					host.sendEventToFE( EID_MISSION_PROGRESS, MPT_CONQUER, g_step )
					clearMission('pve_air_02_03')
					newMission('pve_air_02_04')
					g_step = 3
					host.sgl_repairVehicle( vehicle.getID(), 100 )
					host.sgl_reammoVehicle( vehicle.getID(), 100 )
					if g_pveState.botPlayer[0] != None: g_pveState.botPlayer[0].setSpottedTime()					
					if g_debug: print "Go to next mission"
			elif g_step == 3:
				if g_debug: print "Step - ", g_step
				if cp.cp_getParam('name') == 'pve_air_02_04':
					host.sendEventToFE( EID_MISSION_PROGRESS, MPT_CONQUER, g_step )
					clearMission('pve_air_02_04')
					newMission('pve_air_02_05')
					g_step = 4
					host.sgl_repairVehicle( vehicle.getID(), 100 )
					host.sgl_reammoVehicle( vehicle.getID(), 100 )
					if g_pveState.botPlayer[1] != None: g_pveState.botPlayer[1].setSpottedTime()
					if g_debug: print "Go to next mission"
			elif g_step == 4:
				if g_debug: print "Step - ", g_step
				if cp.cp_getParam('name') == 'pve_air_02_05':
					host.sendEventToFE( EID_MISSION_PROGRESS, MPT_CONQUER, g_step )
					clearMission('pve_air_02_05')
					newMission('pve_air_02_06')
					g_step = 5
					host.sgl_repairVehicle( vehicle.getID(), 100 )
					host.sgl_reammoVehicle( vehicle.getID(), 100 )
					if g_pveState.botPlayer[2] != None: g_pveState.botPlayer[2].setSpottedTime()
					if g_debug: print "Go to next mission"
			elif g_step == 5:
				if g_debug: print "Step - ", g_step
				if cp.cp_getParam('name') == 'pve_air_02_06':
					host.sendEventToFE( EID_MISSION_PROGRESS, MPT_CONQUER, g_step )
					clearMission('pve_air_02_06')
					newMission('pve_air_02_07')
					g_step = 6
					host.sgl_repairVehicle( vehicle.getID(), 100 )
					host.sgl_reammoVehicle( vehicle.getID(), 100 )
					if g_pveState.botPlayer[3] != None: g_pveState.botPlayer[3].setSpottedTime()
					if g_debug: print "Go to next mission"
			elif g_step == 6:
				if g_debug: print "Step - ", g_step
				if cp.cp_getParam('name') == 'pve_air_02_07':
					host.sendEventToFE( EID_MISSION_PROGRESS, MPT_CONQUER, g_step )	# 48 - FEEIDMissionProgress, 0 - MPT_CONQUER
					clearMission('pve_air_02_07')
					newMission('pve_air_02_08')
					g_step = 7
					host.sgl_repairVehicle( vehicle.getID(), 100 )
					host.sgl_reammoVehicle( vehicle.getID(), 100 )
					if g_pveState.botPlayer[4] != None: g_pveState.botPlayer[4].setSpottedTime()
					if g_debug: print "Go to next mission"
			elif g_step == 7:
				if g_debug: print "Step - ", g_step
				if cp.cp_getParam('name') == 'pve_air_02_08':
					host.sendEventToFE( EID_MISSION_PROGRESS, MPT_CONQUER, g_step )	# 48 - FEEIDMissionProgress, 0 - MPT_CONQUER
					clearMission('pve_air_02_08')
					newMission('pve_air_02_09')
					g_step = 8
					host.sgl_repairVehicle( vehicle.getID(), 100 )
					host.sgl_reammoVehicle( vehicle.getID(), 100 )
					if g_pveState.botPlayer[5] != None: g_pveState.botPlayer[5].setSpottedTime()
					if g_debug: print "Go to next mission"
			elif g_step == 8:
				if g_debug: print "Step - ", g_step
				if cp.cp_getParam('name') == 'pve_air_02_09':
					host.sendEventToFE( EID_MISSION_PROGRESS, MPT_CONQUER, g_step )	# 48 - FEEIDMissionProgress, 0 - MPT_CONQUER
					clearMission('pve_air_02_09')
					newMission('pve_air_02_10')
					g_step = 9
					host.sgl_repairVehicle( vehicle.getID(), 100 )
					host.sgl_reammoVehicle( vehicle.getID(), 100 )
					if g_debug: print "Go to next mission"
			elif g_step == 9:
				if g_debug: print "Step - ", g_step
				if cp.cp_getParam('name') == 'pve_air_02_10':
					host.sendEventToFE( EID_MISSION_PROGRESS, MPT_COMPLETE, 0 )	# 48 - FEEIDMissionProgress, 0 - MPT_COMPLETE
					clearMission('pve_air_02_10')
					if g_debug: print "Clear mission"
					host.sgl_setPveResult( g_pveState.kill, g_pveState.death )	# time elapsed, kill, death
					host.sgl_endGame( g_team, bf2.VictoryType.FINISH_PVE, 0 )
					g_step = 10
					host.sgl_repairVehicle( vehicle.getID(), 100 )
					host.sgl_reammoVehicle( vehicle.getID(), 100 )
					return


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

				
				
def onPlayerDeathCQ(victim):
	global g_heliID
	global g_pveState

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

	if g_debug: print 'destroy vehicle'
	if victim.getTeam() == g_team:
		g_pveState.death += 1
		bf2.objectManager.destroyObject( g_heliID )
	else:
		g_pveState.kill += 1
		host.sendEventToFE( 48, MPT_KILL_DEFENDER, g_pveState.kill )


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
	
	
	
def onPlayerSpawn(player, soldier):
	global g_team
	global g_enemyTeam
	global g_pveState

	if g_debug: print "onPlayerSpawn"
	player.killed = False

	playerVeh = player.getVehicle()
	rootVehicle = playerVeh != None and bf2.objectManager.getRootParent(playerVeh) or None

	cp = getOccupyingCP(player)
	if cp != None:
		onCPTrigger(cp.triggerId, cp, rootVehicle, True, None)		
	else:	
		player.setIsInsideCP(False)

	global g_firstSpawn, g_messageTimer
	if not player.isAIPlayer():
		if g_firstSpawn == 1:
			g_firstSpawn = 0
		else:
			if g_messageTimer is not None:
				g_messageTimer.destroy()
				g_messageTimer = None
			def hideHelp(data):
				bf2.gameLogic.hideHelp()
				global g_messageTimer
				g_messageTimer = None
			g_messageTimer = bf2.Timer(hideHelp, 3, 0, None)

def onEnterVehicle(player, vehicle, freeSoldier = False):
	global g_firstEnter
	global g_pveState

	if player == None or vehicle == None:
		return
	rootVehicle = bf2.objectManager.getRootParent(vehicle)

	cp = getOccupyingCP(player)
	# if cp != None:
		# onCPTrigger(cp.triggerId, cp, rootVehicle, True, None)		
	# else:	
	if cp == None:
		player.setIsInsideCP(False)

	if g_firstEnter == 1:
		g_firstEnter = 0

		cmdFormat = "ai.spawnBotIntoVehicle %d %d"
		cmd = cmdFormat % ( g_enemyTeam, g_pveState.aas[0] )
		if g_debug: print cmd
		host.console_run( cmd )
		cmd = cmdFormat % ( g_enemyTeam, g_pveState.aas[1] )
		if g_debug: print cmd
		host.console_run( cmd )
		cmd = cmdFormat % ( g_enemyTeam, g_pveState.aas[2] )
		if g_debug: print cmd
		host.console_run( cmd )
		cmd = cmdFormat % ( g_enemyTeam, g_pveState.aas[3] )
		if g_debug: print cmd
		host.console_run( cmd )
		cmd = cmdFormat % ( g_enemyTeam, g_pveState.aas[4] )
		if g_debug: print cmd
		host.console_run( cmd )
		cmd = cmdFormat % ( g_enemyTeam, g_pveState.aas[5] )
		if g_debug: print cmd
		host.console_run( cmd )
		
		newMission( 'pve_air_02_01' )
		
	vehicleID = vehicle.getID()
	i = 1
	for i in range(0, 6):
		if vehicleID == g_pveState.aas[i]:
			g_pveState.botPlayer[i] = player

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
	for obj in g_controlPoints:
		distanceTo = getVectorDistance(playerPos, obj.getPosition())
		if closestCP == None or distanceTo < closestCPdist:
			closestCP = obj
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
	for obj in g_controlPoints:
		if obj.cp_getParam('name') == cpname:
			if g_debug: print "found cp - ", cpname
			return obj
	return None


# get CP Object from name
def disableAllCP():
	global g_controlPoints
	for obj in g_controlPoints:
		obj.cp_setParam( 'flag', -1 )
		obj.cp_setParam( 'visible', 0 )


def clearMission( missionName ):
	cp = getCPFromName( missionName )
	if cp != None:
		cp.cp_setParam( 'flag', -1 )
		cp.cp_setParam( 'visible', 0 )
#		cp.removeChild("ambstat_tutoring")
#		cp.addChild("ambstat_tutoringhit")
	
		if g_debug: print "clearMission() ", missionName
	else:
		if g_debug: print "Can't find ", missionName

def newMission( missionName ):
	cp = getCPFromName( missionName )
	if cp != None:
		cp.cp_setParam( 'flag', 0 )
		cp.cp_setParam( 'visible', 1 )
		if g_debug: print "newMission() ", missionName
		bf2.gameLogic.setMissionPointPosition( cp.getPosition() )
		if g_debug: print "set new mission point position "
	else:
		if g_debug: print "Can't find ", missionName


# get Spawner Object from name
def getSpawnerFromName( spawnerName ):
	global g_missionObjectSpawners

	if len(g_missionObjectSpawners) == 0: return None

	for spawner in g_missionObjectSpawners:
		if spawner.getName() == spawnerName:
			if g_debug: print "found spawner"
			return spawner
	return None


def spawnObject( spawnerName, team ):
	spawner = getSpawnerFromName( spawnerName )
	if spawner != None:
		if g_debug: print "spawn from ", spawnerName
		return spawner.spawner_spawn( team )

