# conquest scoring

import host
import bf2
import math

from bf2.stats.constants import *
from bf2 import g_scoreDebug
from bf2 import g_debug

g_scoreTable = dict()

#	kill
g_scoreTable['ESC_SCORE_KILL_WITH_VEHICLE'] = 1
g_scoreTable['ESC_SCORE_KILL_USER'] = 2
g_scoreTable['ESC_SCORE_KILL_BOT'] = 1
g_scoreTable['ESC_SCORE_KILL_VEHICLE'] = 1

#	MOS (Military Occupational Specialty)
g_scoreTable['ESC_SCORE_REVIVE'] = 1
g_scoreTable['ESC_SCORE_HEAL'] = 1
g_scoreTable['ESC_SCORE_RESUPPLY'] = 1
g_scoreTable['ESC_SCORE_REPAIR'] = 1

#	assist
g_scoreTable['ESC_SCORE_KILLASSIST_DAMAGE'] = 0.5
g_scoreTable['ESC_SCORE_KILLASSIST_DRIVER'] = 0.5
g_scoreTable['ESC_SCORE_KILLASSIST_PASSENGER'] = 0

#	panelty
g_scoreTable['ESC_SCORE_TEAMKILL'] = -2
g_scoreTable['ESC_SCORE_SUICIDE'] = -2
g_scoreTable['ESC_SCORE_TEAMDAMAGE'] = -1
g_scoreTable['ESC_SCORE_TEAMVEHICLEDAMAGE'] = -1

#	conquest
g_scoreTable['ESC_SCORE_NEUTRALIZE'] = 4
g_scoreTable['ESC_SCORE_NEUTRALIZEASSIST'] = 2
g_scoreTable['ESC_SCORE_CAPTURE'] = 4
g_scoreTable['ESC_SCORE_CAPTUREASSIST'] = 2
g_scoreTable['ESC_SCORE_DEFEND'] = 2

#	strategic
g_scoreTable['ESC_SCORE_STRATEGIC'] = 1
g_scoreTable['ESC_SCORE_STRATEGIC_REPAIR'] = 1

#	MOS in SO
g_scoreTable['ESC_SCORE_MAX_SQUADORDER'] = 10 # to make this tweakable
g_scoreTable['ESC_SCORE_SO_KILL'] = 1
g_scoreTable['ESC_SCORE_SO_REVIVE'] = 2
g_scoreTable['ESC_SCORE_SO_HEAL'] = 1
g_scoreTable['ESC_SCORE_SO_REPAIR'] = 1
g_scoreTable['ESC_SCORE_SO_RESUPPLY'] = 1
g_scoreTable['ESC_SCORE_SO_DESTROY'] = 1




#	kill special soldier
g_scoreTable['ESC_SCORE_KILL_SQUAD_LEADER'] = 1
g_scoreTable['ESC_SCORE_KILL_COMMANDER'] = 3

#	Squad
g_scoreTable['ESC_SCORE_SQUAD_LEADER_BONUS'] = 0.5

#	Squad play
g_scoreTable['ESC_SCORE_SM_REVIVE'] = 1
g_scoreTable['ESC_SCORE_SM_HEAL'] = 1
g_scoreTable['ESC_SCORE_SM_REPAIR'] = 1
g_scoreTable['ESC_SCORE_SM_REAMMO'] = 1


#	score type
ESC_NORMAL = 0
ESC_BONUS = 1
ESC_SQUAD = 2
ESC_CMND = 3


REPAIR_POINT_LIMIT = 50
HEAL_POINT_LIMIT = 50
GIVEAMMO_POINT_LIMIT = 100
TEAMDAMAGE_POINT_LIMIT = 50
TEAMVEHICLEDAMAGE_POINT_LIMIT = 50

REPLENISH_POINT_MIN_INTERVAL = 30	# seconds

#------------------------------------------------------------------------------
#
#	Name : initScoringEscort
#
#------------------------------------------------------------------------------
def initScoringEscort():

	#------------------------------------------------------------------------------
	#	set limits for how many repair HPs etc are needed to get a callback
	#------------------------------------------------------------------------------
	bf2.gameLogic.setHealPointLimit( HEAL_POINT_LIMIT )
	bf2.gameLogic.setRepairPointLimit( REPAIR_POINT_LIMIT )
	bf2.gameLogic.setGiveAmmoPointLimit( GIVEAMMO_POINT_LIMIT )
	bf2.gameLogic.setTeamDamagePointLimit( TEAMDAMAGE_POINT_LIMIT )
	bf2.gameLogic.setTeamVehicleDamagePointLimit( TEAMVEHICLEDAMAGE_POINT_LIMIT )

	# Joon Min 090801, notify the initialized score table to native code
	host.sgl_initScoreTable(g_scoreTable)

	host.registerGameStatusHandler( onGameStatusChanged )
	print "ScoringEscort init"

def deinitScoringEscort():
	host.unregisterGameStatusHandler( onGameStatusChanged )
	host.unregisterHandler('PlayerKilled', onPlayerKilled)
	host.unregisterHandler('PlayerDeath', onPlayerDeath)
	host.unregisterHandler('PlayerRevived', onPlayerRevived)
	host.unregisterHandler('PlayerHealPoint', onPlayerHealPoint)
	host.unregisterHandler('PlayerRepairPoint', onPlayerRepairPoint)
	host.unregisterHandler('PlayerGiveAmmoPoint', onPlayerGiveAmmoPoint)
	host.unregisterHandler('PlayerTeamDamagePoint', onPlayerTeamDamagePoint)
	host.unregisterHandler('PlayerScore', onPlayerScore)
	host.unregisterHandler('VehicleDestroyed', onVehicleDestroyed)
	print "ScoringEscort deinit"

#------------------------------------------------------------------------------
#
#	Name : onGameStatusChanged
#
#------------------------------------------------------------------------------
def onGameStatusChanged(status):

	if status == bf2.GameStatus.Playing:
		host.registerHandler('PlayerKilled', onPlayerKilled)
		host.registerHandler('PlayerDeath', onPlayerDeath)
		host.registerHandler('PlayerRevived', onPlayerRevived)
		host.registerHandler('PlayerHealPoint', onPlayerHealPoint)
		host.registerHandler('PlayerRepairPoint', onPlayerRepairPoint)
		host.registerHandler('PlayerGiveAmmoPoint', onPlayerGiveAmmoPoint)
		host.registerHandler('PlayerTeamDamagePoint', onPlayerTeamDamagePoint)
		host.registerHandler('PlayerScore', onPlayerScore)
		host.registerHandler('VehicleDestroyed', onVehicleDestroyed)
		#host.registerHandler('CommanderAssetRepaired', onCommanderAssetRepaired)
		print "[scoringEscort] onGameStatusChanged(Playing)"

	elif status == bf2.GameStatus.EndGame:
		host.unregisterHandler('PlayerKilled', onPlayerKilled)
		host.unregisterHandler('PlayerDeath', onPlayerDeath)
		host.unregisterHandler('PlayerRevived', onPlayerRevived)
		host.unregisterHandler('PlayerHealPoint', onPlayerHealPoint)
		host.unregisterHandler('PlayerRepairPoint', onPlayerRepairPoint)
		host.unregisterHandler('PlayerGiveAmmoPoint', onPlayerGiveAmmoPoint)
		host.unregisterHandler('PlayerTeamDamagePoint', onPlayerTeamDamagePoint)
		host.unregisterHandler('PlayerScore', onPlayerScore)
		host.unregisterHandler('VehicleDestroyed', onVehicleDestroyed)
		print "[scoringEscort] onGameStatusChanged(EndGame)"

		#giveCommanderEndScore(bf2.playerManager.getCommander(1), bf2.gameLogic.getWinner())
		#giveCommanderEndScore(bf2.playerManager.getCommander(2), bf2.gameLogic.getWinner())



#------------------------------------------------------------------------------
#
#	Name : onPlayerKilled
#
#------------------------------------------------------------------------------
def onPlayerKilled( victim, attacker, weapon, assists, object, activeItemIndex ):

	if g_scoreDebug: print "onPlayerKilled"
	
	killedByEmptyVehicle = False
	countAssists = False

	#------------------------------------------------------------------------------
	#	killed by unknown, no score
	#------------------------------------------------------------------------------
	if attacker == None:
		#	check if killed by vehicle in motion
		if weapon == None and object != None:
			if hasattr( object, 'lastDrivingPlayerIndex' ):
				attacker = bf2.playerManager.getPlayerByIndex( object.lastDrivingPlayerIndex )
				killedByEmptyVehicle = True

		if attacker == None:
			#	Could have been jumping off a cliff and someone could have done him some damage before...
			countAssists = True
			if g_debug: print "No attacker found"

	#------------------------------------------------------------------------------
	#	bail out if we have no victim (happens when killing auto controllers)
	#------------------------------------------------------------------------------
	if victim == None:
		return

	victimVehicle = victim.getVehicle()


	#------------------------------------------------------------------------------
	#	killed by remote controlled vehicle, no score awarded in this game
	#------------------------------------------------------------------------------
	if victimVehicle and victimVehicle.isPlayerControlObject and victimVehicle.getIsRemoteControlled():
		pass
	#------------------------------------------------------------------------------
	#	no attacker, killed by object
	#------------------------------------------------------------------------------
	elif attacker == None:
		#	Could have been jumping off a cliff and someone could have done him some damage before...
		countAssists = True
	#------------------------------------------------------------------------------
	#	killed by self
	#------------------------------------------------------------------------------
	elif attacker == victim:
		# no suicides from own wreck
		if killedByEmptyVehicle and object.getIsWreck():
			return
		####
		attacker.score.suicides += 1
		addScoreESC( attacker, 'ESC_SCORE_SUICIDE' )
		if g_scoreDebug: print "SC::onPlayerKilled() - addScoreESC( ", attacker.getName(), ", SCORE_SUICIDE(", g_scoreTable['SCORE_SUICIDE'], ") )"

	#------------------------------------------------------------------------------
	#	killed by own team
	#------------------------------------------------------------------------------
	elif attacker.getTeam() == victim.getTeam():
		#	no teamkills from wrecks
		if object != None and object.getIsWreck():
			return
			
		#	no teamkills from artillery
		if weapon:
			attackerVehicle = bf2.objectManager.getRootParent(weapon)
			if attackerVehicle and attackerVehicle.isPlayerControlObject and attackerVehicle.getIsRemoteControlled():
				return
		####
		attacker.score.TKs += 1
		addScoreESC( attacker, 'ESC_SCORE_TEAMKILL' )
		if g_scoreDebug: print "SC::onPlayerKilled() - addScoreESC( ", attacker.getName(), ", ESC_SCORE_TEAMKILL(", g_scoreTable['ESC_SCORE_TEAMKILL'], ") )"

		countAssists = True

	#------------------------------------------------------------------------------
	#	killed by enemy
	#------------------------------------------------------------------------------
	else:
		attacker.score.kills += 1
		
		if victim.isAIPlayer():
			####
			addScoreESC( attacker, 'ESC_SCORE_KILL_BOT' )
			if g_scoreDebug: print "SC::onPlayerKilled() - addScoreESC( ", attacker.getName(), ", ESC_SCORE_KILL_BOT(", g_scoreTable['ESC_SCORE_KILL_BOT'], ") )"
		else:
			if attacker.getVehicle() != attacker.getDefaultVehicle():
				####
				addScoreESC( attacker, 'ESC_SCORE_KILL_WITH_VEHICLE' )
				if g_scoreDebug: print "SC::onPlayerKilled() - addScoreESC( ", attacker.getName(), ", ESC_SCORE_KILL_WITH_VEHICLE(", g_scoreTable['ESC_SCORE_KILL_WITH_VEHICLE'], ") )"
			else:
				####
				addScoreESC( attacker, 'ESC_SCORE_KILL_USER' )
				if g_scoreDebug: print "SC::onPlayerKilled() - addScoreESC( ", attacker.getName(), ", ESC_SCORE_KILL_USER(", ['ESC_SCORE_KILL_USER'], ") )"
		
		countAssists = True

		if( victim ):
			victimVehicle = victim.getVehicle()
			if( victimVehicle ):
				#------------------------------------------------------------------------------
				#	check bonus points
				#------------------------------------------------------------------------------
				giveKillBonusPoint( attacker, victimVehicle )

	#------------------------------------------------------------------------------
	#	assister get score
	#------------------------------------------------------------------------------
	if countAssists and victim:
		for a in assists:
			assister = a[0]
			assistType = a[1]

			if assister and assister.getTeam() != victim.getTeam():
				# passenger
				if assistType == 0:
					assister.score.passengerAssists += 1
					####
					addScoreESC( assister, 'ESC_SCORE_KILLASSIST_PASSENGER' )
					if g_scoreDebug: print "SC::onPlayerKilled() - addScoreESC( assist passenger:", assister.getName(), ", ESC_SCORE_KILLASSIST_PASSENGER(", g_scoreTable['ESC_SCORE_KILLASSIST_PASSENGER'], ") )"
				# targeter
				elif assistType == 1:
					# Not used anymore
					pass
				# damage
				elif assistType == 2:
					assister.score.damageAssists += 1
					####
					addScoreESC( assister, 'ESC_SCORE_KILLASSIST_DAMAGE' )
					if g_scoreDebug: print "SC::onPlayerKilled() - addScoreESC( assister:", assister.getName(), ", ESC_SCORE_KILLASSIST_PASSENGER(", g_scoreTable['ESC_SCORE_KILLASSIST_PASSENGER'], ") )"
				# driver passenger
				elif assistType == 3:
					assister.score.driverAssists += 1
					####
					addScoreESC( assister, 'ESC_SCORE_KILLASSIST_DRIVER' )
					if g_scoreDebug: print "SC::onPlayerKilled() - addScoreESC( assist driver:", assister.getName(), ", ESC_SCORE_KILLASSIST_DRIVER(", g_scoreTable['ESC_SCORE_KILLASSIST_DRIVER'], ") )"
				else:
					# unknown kill type
					pass


#------------------------------------------------------------------------------
#
#	Name : onPlayerDeath
#
#------------------------------------------------------------------------------
def onPlayerDeath( victim ):
	if g_scoreDebug: print "ESC_SCORE - onPlayerDeath()"
	if victim == None:
		return

	victim.score.deaths += 1



#------------------------------------------------------------------------------
#
#	Name : onPlayerRevived
#
#------------------------------------------------------------------------------
def onPlayerRevived( victim, attacker ):
	if g_scoreDebug: print "ESC_SCORE - onPlayerRevived()"

	if attacker == None or victim == None or attacker.getTeam() != victim.getTeam():
		return

	if checkGrindBlock( attacker, bf2.objectManager.getRootParent( victim.getVehicle() ) ):
		return

	attacker.score.revives += 1
	####
	addScoreESC( attacker, 'ESC_SCORE_REVIVE' )
	if g_scoreDebug: print "onPlayerHealPoint - addScoreESC( ", attacker.getName(), ", ESC_SCORE_REVIVE(", g_scoreTable['ESC_SCORE_REVIVE'], ") )"

	bf2.gameLogic.sendGameEvent(attacker, 10, 4) #10 = Replenish, 4 = Revive

	if (victim) :
		victimVehicle = victim.getVehicle()
		if (victimVehicle) :
			#------------------------------------------------------------------------------
			#	give squad bonus points and so bonus points and squad leader bonus points
			#------------------------------------------------------------------------------
			giveBonusPoint( attacker, victimVehicle, 'ESC_SCORE_SM_REVIVE', 'ESC_SCORE_SO_REVIVE' )


#------------------------------------------------------------------------------
#
#	Name : onPlayerHealPoint
#
#------------------------------------------------------------------------------
def onPlayerHealPoint( player, object ):
	if g_scoreDebug: print "ESC_SCORE - onPlayerHealPoint()"

	if checkGrindBlock( player, object ):
		return

	player.score.heals += 1
	#------------------------------------------------------------------------------
	#	give points
	#------------------------------------------------------------------------------
	addScoreESC( player, 'ESC_SCORE_HEAL' )
	if g_scoreDebug: print "onPlayerHealPoint - addScoreESC( ", player.getName(), ", ESC_SCORE_HEAL(", g_scoreTable['ESC_SCORE_HEAL'], ") )"

	bf2.gameLogic.sendGameEvent(player, 10, 0) 	# 10 = Replenish, 0 = Heal

	#------------------------------------------------------------------------------
	#	give squad bonus points and so bonus points and squad leader bonus points
	#------------------------------------------------------------------------------
	giveBonusPoint( player, object, 'ESC_SCORE_SM_HEAL', 'ESC_SCORE_SO_HEAL' )



#------------------------------------------------------------------------------
#
#	Name : onPlayerRepairPoint
#
#------------------------------------------------------------------------------
def onPlayerRepairPoint( player, object ):
	if g_scoreDebug: print "ESC_SCORE - onPlayerRepairPoint()"
		
	if checkGrindBlock( player, object ):
		return

	player.score.repairs += 1
	#------------------------------------------------------------------------------
	#	give points
	#------------------------------------------------------------------------------
	addScoreESC( player, 'ESC_SCORE_REPAIR' )
	if g_scoreDebug: print "onPlayerRepairPoint - addScoreESC( ", player.getName(), ", ESC_SCORE_REPAIR(", g_scoreTable['ESC_SCORE_REPAIR'], ") )"

	bf2.gameLogic.sendGameEvent(player, 10, 1) 	# 10 = Replenish, 1 = Repair

	#------------------------------------------------------------------------------
	#	give squad bonus points and so bonus points and squad leader bonus points
	#------------------------------------------------------------------------------
	giveBonusPoint( player, object, 'ESC_SCORE_SM_REPAIR', 'ESC_SCORE_SO_REPAIR' )



#------------------------------------------------------------------------------
#
#	Name : onPlayerGiveAmmoPoint
#
#------------------------------------------------------------------------------
def onPlayerGiveAmmoPoint(player, object):
	if g_scoreDebug: print "ESC_SCORE - onPlayerGiveAmmoPoint()"

	if checkGrindBlock( player, object ):
		return

	#------------------------------------------------------------------------------
	#	give points
	#------------------------------------------------------------------------------
	player.score.ammos += 1
	addScoreESC( player, 'ESC_SCORE_RESUPPLY' )
	if g_scoreDebug: print "onPlayerGiveAmmoPoint - addScoreESC( ", player.getName(), ", ESC_SCORE_RESUPPLY(", g_scoreTable['ESC_SCORE_RESUPPLY'], ") )"

	bf2.gameLogic.sendGameEvent(player, 10, 2) 	# 10 = Replenish, 2 = Ammo

	#------------------------------------------------------------------------------
	#	give squad bonus points and so bonus points and squad leader bonus points
	#------------------------------------------------------------------------------
	giveBonusPoint( player, object, 'ESC_SCORE_SM_REAMMO', 'ESC_SCORE_SO_RESUPPLY' )




#------------------------------------------------------------------------------
#
#	Name : onPlayerTeamDamagePoint
#
#------------------------------------------------------------------------------
def onPlayerTeamDamagePoint( player, object ):
	if g_scoreDebug: print "ESC_SCORE - onPlayerTeamDamagePoint()"

	if player.isCommander():
		return

	vehicleType = getVehicleType( object.templateName )

	if vehicleType == VEHICLE_TYPE_SOLDIER:
		if player.isAlive() and not player.isManDown(): #Don't give point if victim died - teamkill handles this
			#------------------------------------------------------------------------------
			#	give panelty points
			#------------------------------------------------------------------------------
			player.score.teamDamages += 1
			addScoreESC( player, 'ESC_SCORE_TEAMDAMAGE' )
			if g_scoreDebug: print "onPlayerTeamDamagePoint - addScoreESC( ", player.getName(), ", ESC_SCORE_TEAMDAMAGE(", g_scoreTable['ESC_SCORE_TEAMDAMAGE'], ") )"
	else:
		#------------------------------------------------------------------------------
		#	give panelty points
		#------------------------------------------------------------------------------
		player.score.teamVehicleDamages += 1
		addScoreESC( player, 'ESC_SCORE_TEAMVEHICLEDAMAGE' )
		if g_scoreDebug: print "onPlayerTeamDamagePoint - addScoreESC( ", player.getName(), ", ESC_SCORE_TEAMVEHICLEDAMAGE(", g_scoreTable['ESC_SCORE_TEAMVEHICLEDAMAGE'], ") )"




#------------------------------------------------------------------------------
#
#	Name : onPlayerScore
#
#------------------------------------------------------------------------------
def onPlayerScore( player, score ):
	# do nothing
	if g_scoreDebug: print "ESC_SCORE - onPlayerScore()"




#------------------------------------------------------------------------------
#
#	Name : onVehicleDestroyed
#
#------------------------------------------------------------------------------
def onVehicleDestroyed( vehicle, attacker ):
	if g_scoreDebug: print "ESC_SCORE - onVehicleDestroyed()"

	if attacker != None and checkIfOtherTeam( vehicle, attacker ):

		if vehicle.getIsRemoteControlled():
			#	destroy strategic object
			attacker.score.repairs += 1
			addScoreESC( attacker, 'ESC_SCORE_STRATEGIC', ESC_BONUS )
			if g_scoreDebug: print "onVehicleDestroyed - addScoreESC( ", attacker.getName(), ", ESC_SCORE_STRATEGIC(", g_scoreTable['ESC_SCORE_STRATEGIC'], ") )"
			bf2.gameLogic.sendGameEvent(attacker, 10, 5) #10 = Replenish, 5 = DestroyStrategic

		elif string.lower(vehicle.templateName) != "mec_light_soldier" and string.lower(vehicle.templateName) != "us_light_soldier":
			#	destroy vehicle
			attacker.score.repairs += 1
			addScoreESC( attacker, 'ESC_SCORE_KILL_VEHICLE', ESC_BONUS )
			if g_scoreDebug: print "onVehicleDestroyed - addScoreESC( ", attacker.getName(), ", ESC_SCORE_KILL_VEHICLE(", g_scoreTable['ESC_SCORE_KILL_VEHICLE'], ") )"

		#------------------------------------------------------------------------------
		#	give squad bonus points and so bonus points and squad leader bonus points
		#------------------------------------------------------------------------------
		giveBonusPoint( attacker, vehicle, '', 'ESC_SCORE_SO_DESTROY' )


#------------------------------------------------------------------------------
#
#	Name : onCommanderAssetRepaired
#
#------------------------------------------------------------------------------
def onCommanderAssetRepaired( object, attacker ):
	if g_scoreDebug: print "ESC_SCORE - onCommanderAssetRepaired()"

	if checkIfSameTeam( object, attacker ):
		attacker.score.repairs += 1
		addScoreESC( attacker, 'ESC_SCORE_STRATEGIC_REPAIR', ESC_BONUS )
		if g_scoreDebug: print "onCommanderAssetRepaired - addScoreESC( ", attacker.getName(), ", ESC_SCORE_STRATEGIC_REPAIR(", g_scoreTable['ESC_SCORE_STRATEGIC_REPAIR'], ") )"
		bf2.gameLogic.sendGameEvent(attacker, 10, 1) #10 = Replenish, 13 = RepairTitanPart

		#------------------------------------------------------------------------------
		#	give squad bonus points and so bonus points and squad leader bonus points
		#------------------------------------------------------------------------------
		giveBonusPoint( attacker, object, '', 'ESC_SCORE_SO_REPAIR' )
















#------------------------------------------------------------------------------
#
#	Name : addScoreESC
#
#------------------------------------------------------------------------------
def addScoreESC( player, scoreName, type = ESC_NORMAL ):

	if g_scoreDebug: print "AddScoreESC - ", player.getName(), " gets ", g_scoreTable[scoreName]

	#------------------------------------------------------------------------------
	#	Commander doesnt get score for regular actions, only for pure commander tasks.
	#	He also gets punishing points.
	#------------------------------------------------------------------------------
	if not player.isCommander():

		#	add score
		player.score.scoreName = scoreName
		player.score.score += g_scoreTable[scoreName]

		if type == ESC_BONUS:
			player.score.skillScore += g_scoreTable[scoreName]

		elif type == ESC_SQUAD:
			player.score.rplScore += g_scoreTable[scoreName]

	else:
		# command can get only penalty score
		if g_scoreTable[scoreName] < 0:
			player.score.scoreName = scoreName
			player.score.score += g_scoreTable[scoreName]

	#------------------------------------------------------------------------------
	#	commander score
	#------------------------------------------------------------------------------
	commander = bf2.playerManager.getCommander( player.getTeam() )
	if commander != None and commander.isValid() and player != commander and g_scoreTable[scoreName] > 0:
		numPlayers = bf2.playerManager.getNumberOfAlivePlayersInTeam( commander.getTeam() )
		if numPlayers > 0:
			scoreGotten = float(g_scoreTable[scoreName]) / numPlayers
			commander.score.scoreName = scoreName
			commander.score.score += scoreGotten
			commander.score.cmdScore += scoreGotten


#------------------------------------------------------------------------------
#
#	Name : giveKillBonusPoint - ok
#
#------------------------------------------------------------------------------
def giveKillBonusPoint( attacker, victimVehicle ):
	if attacker and victimVehicle and attacker.getIfAcceptedAttackDefendOrder() and victimVehicle.isPlayerControlObject:
		victimsInVehicle = victimVehicle.getOccupyingPlayers()

		for victim in victimsInVehicle:
			if victim:
				# if killed squad leader, get bonus points
				if victim.isSquadLeader():
					addScoreESC( attacker, 'ESC_SCORE_KILL_SQUAD_LEADER', ESC_BONUS )
					if g_scoreDebug: print "SC::giveKillBonusPoint() - addScoreESC( ", attacker.getName(), ", ESC_SCORE_KILL_SQUAD_LEADER(", g_scoreTable['ESC_SCORE_KILL_SQUAD_LEADER'], ") )"
				elif victim.isCommander():
				# if killed a commander, get bonus points
					addScoreESC( attacker, 'ESC_SCORE_KILL_COMMANDER', ESC_BONUS )
					if g_scoreDebug: print "SC::giveKillBonusPoint() - addScoreESC( ", attacker.getName(), ", ESC_SCORE_KILL_COMMANDER(", g_scoreTable['ESC_SCORE_KILL_COMMANDER'], ") )"

		# if kill enemy in the SO
		distanceTo = getVectorDistance( attacker.getOrderPosition(), victimVehicle.getPosition() )
		if distanceTo < attacker.getOrderRadius():
			# get SO bonus points
			addScoreESC( attacker, 'ESC_SCORE_SO_KILL', ESC_BONUS )
			if g_scoreDebug: print "SC::giveKillBonusPoint() - addScoreESC( ", attacker.getName(), ", ESC_SCORE_SO_KILL(", g_scoreTable['ESC_SCORE_SO_KILL'], ") )"
			bf2.gameLogic.sendGameEvent( attacker, 21, 3 ) #21 = Bonus, 3 = SquadMember

			# squad leader can get bonus points
			squadLeader = bf2.playerManager.getSquadLeader( attacker.getTeam(), attacker.getSquadId() )
			if squadLeader and squadLeader != attacker:
				addScoreESC( squadLeader, 'ESC_SCORE_SQUAD_LEADER_BONUS', ESC_SQUAD )
				if g_scoreDebug: print "SC::giveKillBonusPoint() - addScoreESC( ", squadLeader.getName(), ", ESC_SCORE_SQUAD_LEADER_BONUS(", g_scoreTable['ESC_SCORE_SQUAD_LEADER_BONUS'], ") )"
				bf2.gameLogic.sendGameEvent( squadLeader, 21, 1 ) #21 = Bonus, 1 = SquadLeader


#------------------------------------------------------------------------------
#
#	Name : giveBonusPoint
#
#------------------------------------------------------------------------------
def giveBonusPoint( player, object, smBonusScoreName, soBonusScoreName ):
	if object and player and player.getSquadId() > 0 and object.isPlayerControlObject:

		givePointsToSquadLeader = False

		playersInVehicle = object.getOccupyingPlayers()

		for reciever in playersInVehicle:
			#
			if smBonusScoreName != '' and reciever and reciever.getTeam() == player.getTeam() and reciever.getSquadId() == player.getSquadId():
				# squad leader can't get bonus points
				if not player.isSquadLeader():
					####
					addScoreESC( player, smBonusScoreName, ESC_BONUS )
					if g_scoreDebug: print "giveBonusPoint() - addScoreESC( ", player.getName(), ", SM_BONUS(", g_scoreTable[smBonusScoreName], ") )"
					bf2.gameLogic.sendGameEvent( player, 21, 3 ) #21 = Bonus, 3 = SquadMember

					# squad leader can get bonus points
					givePointsToSquadLeader = True

			# if revive soldier in the SO
			if soBonusScoreName != '':
				distanceTo = getVectorDistance( player.getOrderPosition(), object.getPosition() )
				if reciever and distanceTo < player.getOrderRadius():
					# get SO bonus points
					####
					addScoreESC( player, soBonusScoreName, ESC_BONUS )
					if g_scoreDebug: print "giveBonusPoint() - addScoreESC( ", player.getName(), ", SO_BONUS(", g_scoreTable[soBonusScoreName], ") )"
					bf2.gameLogic.sendGameEvent( player, 21, 3 ) #21 = Bonus, 3 = SquadMember
	
					# squad leader can get bonus points
					givePointsToSquadLeader = True

			if givePointsToSquadLeader == True: break


		# squad leader gets bonus points
		if givePointsToSquadLeader == True:
			squadLeader = bf2.playerManager.getSquadLeader( player.getTeam(), player.getSquadId() )
			if squadLeader and squadLeader != player:
				####
				addScoreESC( squadLeader, 'ESC_SCORE_SQUAD_LEADER_BONUS', ESC_SQUAD )
				if g_scoreDebug: print "giveBonusPoint() - addScoreESC( ", squadLeader.getName(), ", ESC_SCORE_SQUAD_LEADER_BONUS(", g_scoreTable['ESC_SCORE_SQUAD_LEADER_BONUS'], ") )"
				bf2.gameLogic.sendGameEvent( squadLeader, 21, 1 ) #21 = Bonus, 1 = Squad Leader










































#------------------------------------------------------------------------------
#
#	Name : getVectorDistance - ok
#
#------------------------------------------------------------------------------
def getVectorDistance( pos1, pos2 ):
	diffVec = [0.0, 0.0, 0.0]
	diffVec[0] = math.fabs(pos1[0] - pos2[0])
	diffVec[1] = math.fabs(pos1[1] - pos2[1])
	diffVec[2] = math.fabs(pos1[2] - pos2[2])

	return math.sqrt(diffVec[0] * diffVec[0] + diffVec[1] * diffVec[1] + diffVec[2] * diffVec[2])



#------------------------------------------------------------------------------
#
#	Name : checkGrindBlock
#
#	Desc : prevent point-exploiting by replenishing same player again
#
#------------------------------------------------------------------------------
def checkGrindBlock( player, object ):

	if object.isPlayerControlObject:
		defPlayers = object.getOccupyingPlayers()
		if len(defPlayers) > 0:
			defPlayer = defPlayers[0]

			if not hasattr( player, 'lastReplenishPointMap' ):
				player.lastReplenishPointMap = {}
			else:
				if defPlayer.index in player.lastReplenishPointMap:
					if player.lastReplenishPointMap[defPlayer.index] + REPLENISH_POINT_MIN_INTERVAL > host.timer_getWallTime():
						return True

			player.lastReplenishPointMap[defPlayer.index] = host.timer_getWallTime()

	return False


#------------------------------------------------------------------------------
#
#	Name : checkIfSameTeam
#
#------------------------------------------------------------------------------
def checkIfSameTeam( object, player ):
	root = bf2.objectManager.getRootParent( object )

	if root.isValid() and player:
		if root.getTeam() == player.getTeam():
			return 1
	return 0


#------------------------------------------------------------------------------
#
#	Name : checkIfOtherTeam
#
#------------------------------------------------------------------------------
def checkIfOtherTeam( object, player ):
	root = bf2.objectManager.getRootParent( object )

	if root.isValid() and player:
		if root.isPlayerControlObject:
			if root.getTeam() != player.getTeam() and root.getTeam() != 0:
				return 1
	return 0

