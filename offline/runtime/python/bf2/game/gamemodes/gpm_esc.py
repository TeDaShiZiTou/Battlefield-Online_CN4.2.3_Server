# Escort
TAKEOVERTYPE_CAPTURE = 1
TAKEOVERTYPE_NEUTRALIZE = 2

Top = 0
Middle = 1
Bottom = 2

import host
import bf2
import math
#import gpm_cq

from game.scoringEscort import initScoringEscort
from game.scoringEscort import deinitScoringEscort
from game.scoringEscort import addScoreESC
from game.scoringEscort import g_scoreTable

from bf2 import g_debug

g_scoreTable['SCORE_VEHICLE_BROKEN_ATTACKER'] = 2
g_scoreTable['SCORE_VEHICLE_BROKEN_TEAM'] = 1
g_scoreTable['SCORE_VEHICLE_REPAIR'] = 1


g_controlPoints = []
g_escortingTeam = 0 # Values: 1 or 2 Set the escorting team, if anything but 1 or 2 is set the team will be set on first entry of missionCriticalObject. /Niklas Henriks
g_missionCriticalObject = "not_init" #Name of the template that is the escorted vehicle is set in onGameStatusChanged(). /Niklas Henriks
g_status = -1
g_cpOrderList = []

g_tankDistance1stRound = 0
g_tankDistance2ndRound = 0
g_elapsedTime1stRound = 0
g_elapsedTime2ndRound = 0

def init():
	if g_debug: print "gpm_esc.py initializing..."
	initScoringEscort()

	# events hook
	host.registerGameStatusHandler(onGameStatusChanged)
	if host.sgl_getIsAIGame() == 1:
		host.sh_setEnableCommander(0)
	else:
		host.sh_setEnableCommander(1)

	host.registerHandler('TimeLimitReached', onTimeLimitReached, 1)
	host.registerHandler('NoPlayersInTeam', onNoPlayersInTeam, 1)

	g_cpOrderList.append("cpname_sk_esc_gasstation")
	g_cpOrderList.append("cpname_sk_esc_street")
	g_cpOrderList.append("cpname_sk_esc_square")
	g_cpOrderList.append("cpname_sk_esc_market")
	g_cpOrderList.append("cpname_sk_esc_trainaccident")

	print "gpm_esc.py initialized"


def deinit():
	global g_cpOrderList
	g_cpOrderList = []
	bf2.triggerManager.destroyAllTriggers()
	global g_controlPoints
	g_controlPoints = []
	global g_escortingTeam
	g_escortingTeam = -1
	global g_missionCriticalObject
	g_missionCriticalObject = "not_init"
	
	host.unregisterGameStatusHandler(onGameStatusChanged)
	
	host.unregisterHandler('NoPlayersInTeam', onNoPlayersInTeam)
	host.unregisterHandler('TimeLimitReached', onTimeLimitReached)	
	host.unregisterHandler('ControlPointChangedOwner', onCPStatusChange)
#	host.unregisterHandler('TicketLimitReached', onTicketLimitReached)
#	host.unregisterHandler('PlayerDeath', onPlayerDeathEsc)
	host.unregisterHandler('PlayerKilled', onPlayerKilledEsc)
	host.unregisterHandler('PlayerRevived', onPlayerRevived)
	host.unregisterHandler('PlayerSpawn', onPlayerSpawn)
	host.unregisterHandler('EnterVehicle', onEnterVehicle)
	host.unregisterHandler('ExitVehicle', onExitVehicle)
	host.unregisterHandler('VehicleEngineBroken', onVehicleEngineBroken)
	host.unregisterHandler('VehicleEngineRepair', onVehicleEngineRepair)

	deinitScoringEscort()

	print "gpm_esc.py uninitialized"

def onGameStatusChanged(status):
	global g_escortingTeam
	global g_missionCriticalObject
	global g_controlPoints
	global g_status
	
	g_status = status

	if checkMask(host.sgl_getPlayInverted(), 1):
		print "Seting team 1 for tank"
		g_escortingTeam = 1
		g_missionCriticalObject = "rutnk_t90_escort"
	else:
		print "Seting team 2 for tank"
		g_escortingTeam = 2
		g_missionCriticalObject = "ustnk_m1a2_escort"

	if status == bf2.GameStatus.Playing: 
		# add control point triggers
		g_controlPoints = bf2.objectManager.getObjectsOfType('dice.hfe.world.ObjectTemplate.ControlPoint')
		#gpm_cq.g_controlPoints = g_controlPoints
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

		host.registerHandler('ControlPointChangedOwner', onCPStatusChange)

		# setup ticket system
		ticketsTeam1 = calcStartTickets(bf2.gameLogic.getDefaultTickets(1))
		ticketsTeam2 = calcStartTickets(bf2.gameLogic.getDefaultTickets(2))
		
		#bf2.gameLogic.setTickets(1, ticketsTeam1)
		#bf2.gameLogic.setTickets(2, ticketsTeam2)
	
		bf2.gameLogic.setTicketState(1, 0)
		bf2.gameLogic.setTicketState(2, 0)
	
		bf2.gameLogic.setTicketLimit(1, 1, 0)
		bf2.gameLogic.setTicketLimit(2, 1, 0)
		bf2.gameLogic.setTicketLimit(1, 2, 10)
		bf2.gameLogic.setTicketLimit(2, 2, 10)
		bf2.gameLogic.setTicketLimit(1, 3, int(ticketsTeam1*0.1))
		bf2.gameLogic.setTicketLimit(2, 3, int(ticketsTeam2*0.1))
		bf2.gameLogic.setTicketLimit(1, 4, int(ticketsTeam1*0.2))
		bf2.gameLogic.setTicketLimit(2, 4, int(ticketsTeam2*0.2))

#		host.registerHandler('TicketLimitReached', onTicketLimitReached)
#		updateTicketLoss()

		# player events
#		host.registerHandler('PlayerDeath', onPlayerDeathEsc)
		host.registerHandler('PlayerKilled', onPlayerKilledEsc)
		host.registerHandler('PlayerRevived', onPlayerRevived)
		host.registerHandler('PlayerSpawn', onPlayerSpawn)
		host.registerHandler('EnterVehicle', onEnterVehicle)
		host.registerHandler('ExitVehicle', onExitVehicle)
		host.registerHandler('VehicleEngineBroken', onVehicleEngineBroken)
		host.registerHandler('VehicleEngineRepair', onVehicleEngineRepair)

		updateSupplyLines(1)	

		if g_debug: print "Supplylines gamemode initialized."
	else:
		bf2.triggerManager.destroyAllTriggers()
#		g_controlPoints = []

def showControlGroups(): # temporary help function
	global g_controlPoints
	for obj in g_controlPoints:
		# check this CP's required groups
		if g_debug: print "Checking cp %s: team=%d group=%d supplyteam1=%d supplyteam2=%d" % \
			(obj.templateName, obj.cp_getParam('team'), obj.getSupplyGroupId(), hasSupply(obj, 1), hasSupply(obj, 2))

def hasSupply(cp, team):
	global g_escortingTeam
	if g_debug: print "Checking supply for cp", cp.templateName, "team", team, "..."
	if team != g_escortingTeam:
		return False
	
	if cp.cp_getParam('onlyTakeableByTeam') != 0 and cp.cp_getParam('onlyTakeableByTeam') != team:
		print "In hasSupply - onlyTakeableByTeam fail"
		return False
		
	groupsNeeded = cp.cp_getParam('supplyGroupsNeeded', team)
	optionalSupply = 0
	for grp in groupsNeeded:
		groupId = grp[0]
		optional = grp[1] # option needed ?

		print "CP %s team %d needs supply from group %d(%d)" % (cp.templateName, team, groupId, optional)
		if optional == True:
			if hasGroupUnderControl(team, groupId):
				optionalSupply += getSupplyValue(team, groupId)
		else:
			if hasGroupUnderControl(team, groupId) != True:
				print "   => required group %d not under control." % (groupId)
				return False
			else:
				optionalSupply += getSupplyValue(team, groupId)

#		if hasGroupUnderControl(team, groupId):
#			optionalSupply += getSupplyValue(team, groupId)
#		else if optional == True:
#			print "=> required group %d not under control." % (groupId)
#			return False
	supplyNeeded = cp.cp_getParam('supplyValueNeeded', team)

	if optionalSupply < supplyNeeded:
		print "   => %s team %d: Not enough supply value (%d < %d)" % (cp.templateName, team, optionalSupply, supplyNeeded)
		return False
	else:
		print "   => %s team %d: enough supply value (%d < %d)" % (cp.templateName, team, optionalSupply, supplyNeeded)
	return True
	
def getSupplyValue(team, grp):
	cpsInGroup = host.sgl_getControlPointsInGroup(grp)
	
	supplyValue = 0
	for cp in cpsInGroup:
		value = cp.cp_getParam('supplyValue', team)
		if value != -1:
			supplyValue += value
		else:
			print "getSupplyValue(team, grp) fail!!"
		
	return supplyValue
	
	
def hasGroupUnderControl (team, grp):
	# check this groups supply status
	cpsInGroup = host.sgl_getControlPointsInGroup(grp)
	
	for cp in cpsInGroup:
		if cp.cp_getParam('team') != team:
			return False
	
	return True

def updateSupplyLines(gameStatusChanged):
	global g_escortingTeam
	print "Updating supplylines"

	cps = g_controlPoints

	for obj in cps:
		#check this CP's required groups
		if obj.cp_getParam('unableToChangeTeam'):
			print "CP ", obj.templateName ," is not allowed to change team"
		else:
			hasSupply1 = hasSupply(obj, 1)
			hasSupply2 = hasSupply(obj, 2)
			
			if hasSupply1 == True:
				print "   allowCaptureByTeam(%s, 1) == True" % (obj.templateName)
				if not obj.cp_getParam('allowCaptureByTeam', 1):
					obj.cp_setParam('allowCaptureByTeam', 1, True)	
			else:
				print "   allowCaptureByTeam(%s, 1) == False" % (obj.templateName)
				if obj.cp_getParam('allowCaptureByTeam', 1):
					obj.cp_setParam('allowCaptureByTeam', 1, False)

			if hasSupply2 == True:
				print "   allowCaptureByTeam(%s, 2) == True" % (obj.templateName)
				if not obj.cp_getParam('allowCaptureByTeam', 2):
					obj.cp_setParam('allowCaptureByTeam', 2, True)	
			else:
				print "   allowCaptureByTeam(%s, 2) == False" % (obj.templateName)
				if obj.cp_getParam('allowCaptureByTeam', 2):	
					obj.cp_setParam('allowCaptureByTeam', 2, False)

	for obj in cps:
		if obj.cp_getParam('allowCaptureByTeam', g_escortingTeam) and obj.cp_getParam('team') != g_escortingTeam:
			print "### CP %s can be capture" % (obj.templateName)
						
def supplyLinesAllowTakeover(cp, team):
	if not cp.cp_getParam('allowCaptureByTeam', team):
		print "No supply to cp %s from team %d" % (cp.templateName, team)
		return False
				
	return True		

# called when the ticket state should be updated (for triggering messages and sounds based on tickets left)
def updateTicketWarning(team, limitId):
	pass
#	gpm_cq.updateTicketWarning(team, limitId)

# wrap gpm_cq as most logic is identical
def calculateTankDistance():
	global g_escortingTeam
	global g_cpOrderList

	prevCaptured = 1
	playerInTank = 0
	tankPosition = None
	prevPosition = (0, 0, 0)

	for p in bf2.playerManager.getPlayers():
		if p != None and p.getTeam() == g_escortingTeam:
			pv = p.getVehicle()
			if pv != None:
				rootVehicle = bf2.objectManager.getRootParent(pv)
				if rootVehicle != None and rootVehicle.templateName == g_missionCriticalObject:
					tankPosition = rootVehicle.getPosition()
					playerInTank = 1
					break

	# if ai is not in tank yet, tank position will be set by first cp position
	if playerInTank != 1 and len(g_cpOrderList) > 0:
		for cp in g_controlPoints:
			if cp.templateName == g_cpOrderList[0]:
				tankPosition = cp.getPosition()
				break

	if tankPosition == None:
		if len(g_controlPoints) > 0:
			tankPosition = g_controlPoints[0].getPosition()
		else:
			return 0

	tankDistance = 0
	for cpName in g_cpOrderList:
		position = (0, 0, 0)
		captured = -1
		for cp in g_controlPoints:
			if cp.templateName == cpName:
				if cp.cp_getParam('team') == g_escortingTeam:
					captured = 1
				else:
					captured = 0
				position = cp.getPosition()

		if captured == 0:
			if prevCaptured != 0:
				# distance between tank and target cp
				tankDistance = getVectorDistance(tankPosition, position)
			else:
				# distance between target cp and next cp
				tankDistance += getVectorDistance(prevPosition, position)
		prevCaptured = captured
		prevPosition = position
	return tankDistance

def onTimeLimitReached(value):
	global g_escortingTeam
	global g_tankDistance1stRound
	global g_tankDistance2ndRound
	global g_elapsedTime1stRound
	global g_elapsedTime2ndRound

	winner = 0
	victoryType = bf2.VictoryType.DRAW
	currentRound = bf2.gameLogic.getCurrentRound()
	if  currentRound == 1:
		victoryType = bf2.VictoryType.DEFEND_WIN_TIMELIMIT
		g_tankDistance1stRound = calculateTankDistance()
		g_tankDistance2ndRound = 0
		
		g_elapsedTime1stRound = bf2.gameLogic.getPlayTime()
		g_elapsedTime2ndRound = 0

		if g_escortingTeam == 1:
			winner = 2
		elif g_escortingTeam == 2:
			winner = 1
	elif currentRound == 2:
		victoryType = bf2.VictoryType.WIN_TANKDISTANCE
		g_tankDistance2ndRound = calculateTankDistance()
		g_elapsedTime2ndRound = bf2.gameLogic.getPlayTime()

		if(g_tankDistance1stRound < g_tankDistance2ndRound):
			if g_escortingTeam == 1:
				winner = 2
			elif g_escortingTeam == 2:
				winner = 1
		elif (g_tankDistance1stRound > g_tankDistance2ndRound):
			winner = g_escortingTeam
		else:
			winner = 0

	print "TimeLimitReached (%d/%d)" % (currentRound, bf2.gameLogic.getTotalRound())
	print "1st round time : %d, distance : %d" % (g_elapsedTime1stRound, g_tankDistance1stRound)
	print "2nd round time : %d, distance : %d" % (g_elapsedTime2ndRound, g_tankDistance2ndRound)
	print "winner : ", winner
	host.sgl_setEscortResult(g_elapsedTime1stRound, g_elapsedTime2ndRound, g_tankDistance1stRound, g_tankDistance2ndRound)
	host.sgl_endGame(winner, victoryType, 0)

def onNoPlayersInTeam(team):
	winner = (2 - team) + 1
	victoryType = bf2.VictoryType.WIN_WITHDRAW
	host.sgl_endGame(winner, victoryType, 0)

#def updateTicketLoss():
#	gpm_cq.updateTicketLoss()
	
#def onTicketLimitReached(team, limitId):
#	gpm_cq.onTicketLimitReached(team, limitId)
#	pass
	
#def onPlayerDeathEsc(victim, vehicle):
#	gpm_cq.onPlayerDeathCQ(victim, vehicle)
	
def onPlayerKilledEsc(victim, attacker, weapon, assists, object, activeItemIndex): #trasig!
	if not victim: 
		return
	
	victim.killed = True
	
def onPlayerRevived(victim, attacker):
	# update flag takeover status if victim was in a CP radius
	victim.killed = False
	
	cp = getOccupyingCP(victim)
	if cp != None:
		onCPTrigger(-1, cp, victim.getVehicle(), True, None)
	else:	
		victim.setIsInsideCP(False)
	
def onPlayerSpawn(player, soldier):
	player.killed = False
	rootVehicle = bf2.objectManager.getRootParent(player.getVehicle())

	cp = getOccupyingCP(player)
	if cp != None:
		onCPTrigger(cp.triggerId, cp, rootVehicle, True, None)		
	else:	
		player.setIsInsideCP(False)
	
def onEnterVehicle(player, vehicle, freeSoldier = False):
	global g_missionCriticalObject
	global g_escortingTeam
	if player == None or vehicle == None:
		return
	if vehicle.templateName == g_missionCriticalObject:
		if g_escortingTeam != 1 and g_escortingTeam != 2: g_escortingTeam = player.getTeam()
		print "special vehicle - %s - taken by team %d!" % (vehicle.templateName, g_escortingTeam)
	
	rootVehicle = bf2.objectManager.getRootParent(vehicle)
	# update flag takeover status if player in a CP radius
	cp = getOccupyingCP(player)
	if cp != None:
		onCPTrigger(cp.triggerId, cp, rootVehicle, True, None)		
	else:	
		player.setIsInsideCP(False)
	
def onExitVehicle(player, vehicle):	
	#Player remaining in vehicle might capture CP
	if vehicle != None:
		playersInVehicle = vehicle.getOccupyingPlayers()
		if len(playersInVehicle) != 0:
			remainingPlayer = playersInVehicle[0]
			if remainingPlayer != None:
				cpRm = getOccupyingCP(remainingPlayer)
				remVeh = remainingPlayer.getVehicle()
				if cpRm != None and remVeh != None:
					onCPTrigger(cpRm.triggerId, cpRm, bf2.objectManager.getRootParent(remVeh), True, None)
				else:
					remainingPlayer.setIsInsideCP(False)

	if player == None:
		return

	# update flag takeover status if player in a CP radius
	cp = getOccupyingCP(player)
	pVeh = player.getVehicle()
	if cp != None and pVeh != None:
		onCPTrigger(cp.triggerId, cp, bf2.objectManager.getRootParent(pVeh), True, None)		
	else:		
		player.setIsInsideCP(False)

#called when someone enters or exits cp radius
def onCPTrigger(triggerId, cp, vehicle, enter, userData):
	global g_missionCriticalObject
	global g_escortingTeam
	
	if not g_status == bf2.GameStatus.Playing: return
	if not cp.isValid(): return
	
	attackingTeam = g_escortingTeam

	if attackingTeam > 0:
		if not supplyLinesAllowTakeover(cp, attackingTeam):		
			if vehicle:	
				playersInVehicle = vehicle.getOccupyingPlayers()
				for p in playersInVehicle:
					p.setIsInsideCP(0)				
			return

	print "Ok cp %s had supply. Attacking team=%d, cpteam=%d" % (cp.templateName, attackingTeam, cp.cp_getParam('team'))
	tankDistance = calculateTankDistance()
	print "Tank distance = ", tankDistance
	
	#
	if not cp.isValid(): return

	if vehicle and vehicle.getParent(): return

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
	isTankInCPRadius = 0
	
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
				pv = p.getVehicle()
				if pv != None:
					rv = bf2.objectManager.getRootParent(pv)
					if rv != None and p.getTeam() == g_escortingTeam and rv.templateName == g_missionCriticalObject:
						isTankInCPRadius = 1
						print "Escorting taking %s driver is %s" % (rv.templateName, p.getName())

	# determine who is taking control
	if isTankInCPRadius:
		#raise flag if already ours, or at bottom and neutral. Otherwise lower first.
		if cp.cp_getParam('flag') == attackingTeam or (cp.flagPosition == Bottom and cp.cp_getParam('team') == 0):
			# our flag, raise
			if g_debug: print "Flag is going up!"
			attackOverWeight = 5
			timeToChangeControl = cp.cp_getParam('timeToGetControl')
		else:
			# other team raised flag, lower first		
			if g_debug: print "Flag is going down!"
			attackOverWeight = -5
			timeToChangeControl = cp.cp_getParam('timeToLoseControl')
	else:
		print "No Escorting taking"
		timeToChangeControl = 0

	if cp.cp_getParam('onlyTakeableByTeam') != 0 and cp.cp_getParam('onlyTakeableByTeam') != attackingTeam:
		return

	if attackingTeam != 0 and not cp.cp_getParam('allowCaptureByTeam', attackingTeam):
		return	

	# flag can only be changed when at bottom	
	newTeam = 0
	if cp.cp_getParam('team') == 1:
		newTeam = 2
	elif cp.cp_getParam('team') == 2:
		newTeam = 1

	if cp.flagPosition == Bottom and (newTeam == 0 or cp.cp_getParam('allowCaptureByTeam', newTeam)):
		if g_debug: print "Flag changed to: ", attackingTeam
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

	if cp.flagPosition == Top and takeOverChangePerSecond > 0:
		cp.cp_setParam('onlyTakeableByTeam', attackingTeam)

	cp.cp_setParam('takeOverChangePerSecond', takeOverChangePerSecond)
					
def onCPStatusChange(cp, top):
	global g_controlPoints
	global g_tankDistance1stRound
	global g_tankDistance2ndRound
	global g_elapsedTime1stRound
	global g_elapsedTime2ndRound
	
	updateSupplyLines(0)

	scoringTeam = -1
	
	if cp.cp_getParam('team') != 0:
		if not top:
			# neutralize
			if cp.cp_getParam('team') == 1:
				scoringTeam = 2
			else:
				scoringTeam = 1
			if not cp.cp_getParam('allowCaptureByTeam', scoringTeam):
				onCPTrigger(cp.triggerId, cp, 0, 0, 0)
#				updateTicketLoss()
				return
	else:
		if top:
			# capture
			if not cp.cp_getParam('allowCaptureByTeam', cp.cp_getParam('flag')):
				onCPTrigger(cp.triggerId, cp, 0, 0, 0)
#				updateTicketLoss()
				return		

	#
	playerId = -1
	takeoverType = -1
	newTeam = -1
	scoringTeam = -1
	capture = 0
	
	if top:	cp.flagPosition = Top
	else:   	cp.flagPosition = Bottom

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
			capture = 1
		else:
			# hit bottom, but still neutral
			pass

	# update control point
	cp.cp_setParam('playerId', playerId) #always set player first

	if newTeam != -1 and cp.cp_getParam('team') != newTeam:
		cp.cp_setParam('team', newTeam)

	# Supplylines pin
	if takeoverType == TAKEOVERTYPE_CAPTURE and newTeam > 0:
		nrOfEnemyCp = 0
	
		for obj in g_controlPoints:
			if obj.cp_getParam('team') != newTeam:
				nrOfEnemyCp += 1
	
		if nrOfEnemyCp == 0:
			for p in bf2.playerManager.getPlayers():
				if p != None and p.getTeam() == newTeam:
					p.score.fullCaptures = 1

	onCPTrigger(cp.triggerId, cp, 0, 0, 0)
#	updateTicketLoss()
	updateSupplyLines(0)

	if capture == 1:
		cpsTaken = 0
		cpsTotal = 0
		for obj in g_controlPoints:
			print "!!! %s CP : Team %d" % (obj.templateName, obj.cp_getParam('team'))
			cpsTotal += 1
			if obj.cp_getParam('team') == g_escortingTeam:
				cpsTaken += 1
		print "Flags Taken: %d, Total no flags: %d" % (cpsTaken, cpsTotal)
		if cpsTaken == cpsTotal:
			winner = g_escortingTeam
			currentRound = bf2.gameLogic.getCurrentRound()
			if currentRound == 1:
				winner = g_escortingTeam
				g_tankDistance1stRound = 0
				g_tankDistance2ndRound = 0
				g_elapsedTime1stRound = bf2.gameLogic.getPlayTime()
				g_elapsedTime2ndRound = 0
			elif currentRound == 2:
				winner = g_escortingTeam
				g_tankDistance2ndRound = 0
				g_elapsedTime2ndRound = bf2.gameLogic.getPlayTime()

			print "All CP are taken (%d/%d)" % (currentRound, bf2.gameLogic.getTotalRound())
			print "1st round time : %d, distance : %d" % (g_elapsedTime1stRound, g_tankDistance1stRound)
			print "2nd round time : %d, distance : %d" % (g_elapsedTime2ndRound, g_tankDistance2ndRound)
			print "winner : ", winner
			host.sgl_setEscortResult(g_elapsedTime1stRound, g_elapsedTime2ndRound, g_tankDistance1stRound, g_tankDistance2ndRound)
			host.sgl_endGame(winner, bf2.VictoryType.ATTACK_WIN_ALLCP_CAPTURED, 0)
	
def getAttackerTeam(attacker):
    if attacker != None:
        return attacker.getTeam();
    return -1

def onVehicleEngineBroken(vehicle, attacker):
	global g_missionCriticalObject
	global g_escortingTeam
	if vehicle:
		if attacker != None:
			attackerName = attacker.getName()
		else:
			attackerName = "None"
		print "gpm_esc: Vehicle '%s' broken by %s (team %d)" % (vehicle.templateName, attackerName, getAttackerTeam(attacker))
		if attacker != None and vehicle.templateName == g_missionCriticalObject and (g_escortingTeam == 1 or g_escortingTeam == 2):
			print "%s add vehicle broken solo score" % (attacker.getName())
			addScoreESC(attacker, 'SCORE_VEHICLE_BROKEN_ATTACKER')
			bf2.gameLogic.sendGameEvent(attacker, 10, 5) 	# 10 = Replenish, 5 = Destroy
		
			for p in bf2.playerManager.getPlayers():
				if p.getTeam() == attacker.getTeam() and p != attacker:
					print "%s add vehicle broken team score" % (p.getName())
					addScoreESC(p, 'SCORE_VEHICLE_BROKEN_TEAM')
					bf2.gameLogic.sendGameEvent(p, 10, 5) 	# 10 = Replenish, 5 = Destroy

def onVehicleEngineRepair(player, vehicle):
	global g_missionCriticalObject
	global g_escortingTeam
	if vehicle:
		print "gpm_esc: Vehicle '%s' repair by %s (team %d)" % (vehicle.templateName, player, getAttackerTeam(player))
		if player != None and vehicle.templateName == g_missionCriticalObject and (g_escortingTeam == 1 or g_escortingTeam == 2):
			player.score.repairs += 1
			print "%s add vehicle repair solo score" % (player.getName())
			addScoreESC(player, 'SCORE_VEHICLE_REPAIR')
			bf2.gameLogic.sendGameEvent(player, 10, 1) 	# 10 = Replenish, 1 = Repair

#return 1 of the object is the mission critical object
def checkIfMissionCriticalObject(object):
	global g_missionCriticalObject
	if object != g_missionCriticalObject:
		return 0
	else:
		return 1

def checkMask(mask, bit):
	return mask & (1 << bit)
	
def setTankDistance():
	tankDistance = calculateTankDistance()
	host.sgl_setTankDistance(tankDistance)
	
def getOccupyingCP(player):
	if player == None: return None

	vehicle = player.getVehicle()
	if vehicle == None: return None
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
		if o == None: break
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
	
def calcStartTickets(mapDefaultTickets):
	return int(mapDefaultTickets * (bf2.serverSettings.getTicketRatio() / 100.0))
