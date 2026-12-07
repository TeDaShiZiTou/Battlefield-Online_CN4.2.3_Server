import sys
import time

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

g_player = None
g_squadLeaderBotID = -1
g_botID0 = -1
g_botID1 = -1
g_botID2 = -1
g_botID3 = -1
g_botID4 = -1
g_botID5 = -1
g_botID6 = -1

g_debug = 0

EID_Explain_Tip_For_Squad_Training = 73

Squad_Leader_Respawn_Tip = 0
Squad_Leader_Order_Tip = 1
Capture_CP_Gauge_Tip = 2
Capture_CP_Gauge_By_Bot_Tip = 3
Hotel_CP_Captured_Tip = 4
Hotel_CP_Captured_By_Bot_Tip = 5
Commander_Order_Tip = 6
Squad_Menu_Tip = 7
Ticket_Bleeding_Tip = 8
Ticket_Bleeding_By_Bot_Tip = 9
Square_CP_Captured_Tip = 10
Square_CP_Captured_By_Bot_Tip = 11
Hide_Tip = 99

def setIndentHeader():
  global g_rootFrame

  g_rootFrame = sys._getframe(1)

def printIndent(text):
  global g_rootFrame

  depth = 0
  header = ""
  while(sys._getframe(depth) != g_rootFrame):
    header += " "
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
  global g_player, g_squadLeaderBotID, g_botID0, g_botID1, g_botID2, g_botID3, g_botID4, g_botID5, g_botID6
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
  g_player = None
  g_squadLeaderBotID = -1
  g_botID0 = -1
  g_botID1 = -1
  g_botID2 = -1
  g_botID3 = -1
  g_botID4 = -1
  g_botID5 = -1
  g_botID6 = -1
  if g_debug: print "gpm_pve_sql_easy init()"
  host.registerGameStatusHandler(onGameStatusChanged)
  host.sh_setEnableCommander(1)
  host.registerHandler('TimeLimitReached', onTimeLimitReached, 1)
  host.registerHandler('VehicleSpawn', onVehicleSpawned)

  print "gpm_pve_sql_easy.py initialized"

def deinit():
  if g_debug: print "gpm_pve_sql_easy deinit()"
  bf2.triggerManager.destroyAllTriggers()
  global g_controlPoints
  g_controlPoints = []

  # reset console cheats.
  host.console_run( "gameLogic.showSquadSystemInPveGame 0" )
  host.console_run( "gameLogic.artilleryMode 0" )
  host.console_run( "gameLogic.supplyMode 0" )
  host.console_run( "gameLogic.vehicleMode 0" )
  host.console_run( "gameLogic.noDamage 0" )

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

  host.unregisterHandler('SquadOrder', onSquadOrder)
  host.unregisterHandler('CommanderOrder', onCommanderOrder)
  host.unregisterHandler('ArtilleryFired', onArtilleryFired)
  host.unregisterHandler('PlayerInControlPoint', onPlayerInControlPoint)

  host.unregisterHandler('PlayerHealPoint', onPlayerHealPoint)
  
  if g_debug: print "gpm_pve_sql_easy.py uninitialized"

def _ensureTrainingLocalTeam():
  global g_team, g_enemyTeam, g_localPlayer, g_player
  for p in bf2.playerManager.getPlayers():
    if g_localPlayer == None or not p.isAIPlayer():
      g_localPlayer = p
      if not p.isAIPlayer():
        g_player = p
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
  global g_squadLeaderBotID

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

    host.registerHandler('SquadOrder', onSquadOrder)
    host.registerHandler('CommanderOrder', onCommanderOrder)
    host.registerHandler('ArtilleryFired', onArtilleryFired)

    host.registerHandler('PlayerInControlPoint', onPlayerInControlPoint)

    host.registerHandler('PlayerHealPoint', onPlayerHealPoint)
    
    if g_debug: print "PVE_sql_easy gamemode initialized."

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
    host.console_run( "aiSettings.setAutoSpawnBots 0" )
    _ensureTrainingLocalTeam()
    print str(g_squadLeaderBotID)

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
  global g_bipodId0
  global g_bipodId1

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
  
  if spawner.getName() == "osname_pve_sql_basic_03_smg":
    g_bipodId0 = vehicle.getID()
  if spawner.getName() == "osname_pve_sql_basic_03_#vehicletype#":
    g_bipodId1 = vehicle.getID()
    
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

  if top:  cp.flagPosition = Top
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
        
def onPlayerDeathCQ(victim, vehicle):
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
    
  onMissionPlayerDeath(victim, vehicle)  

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
  print "onPlayerRevived"
  onMissionPlayerRevived(victim, attacker)

  # update flag takeover status if victim was in a CP radius
  victim.killed = False
  
  cp = getOccupyingCP(victim)
  if cp != None:
    onCPTrigger(-1, cp, victim.getVehicle(), True, None)
  else:  
    victim.setIsInsideCP(False)

def onMissionPlayerRevived(victim, attacker):  
  for activeMission in activeMissions:
    activeMission.onPlayerRevived(victim, attacker)

# handle onPlayerSpawn
def onPlayerSpawn(player, vehicle):
  global g_firstSpawn
  global g_team
  global g_localPlayer, g_player

  if g_debug: print "onPlayerSpawn"
  player.killed = False
  if not player.isAIPlayer():
    if g_localPlayer == None:
      g_localPlayer = player
    if g_player == None:
      g_player = player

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
  print("onVehicleFullRepaired")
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

# Mission
class Mission(object):
  def __init__(self, parent):
    printHeader(self.__class__.__name__)
    self.parent = parent
    self.success = False
    self.missionText = ""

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
    printHeader(self.__class__.__name__)

  # handle onPickupkit
  def onPickupKit(self, player, item):
    printHeader(self.__class__.__name__)

  # handle onPlayerKilled
  def onPlayerDeath(self, victim, vehicle):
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
    printHeader(self.__class__.__name__)
  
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
    bf2.gameLogic.showHelp("tut_bas_war_ovh")

  # handle squad Order
  def onSquadOrder(self, team, squadId, pos, orderType, orderFrom):
    printHeader(self.__class__.__name__)

  # handle commander Order
  def onCommanderOrder(self, pos, orderType):
    printHeader(self.__class__.__name__)

  # handle artillery fired
  def onArtilleryFired(self, pos):
    printHeader(self.__class__.__name__)

  def onPlayerInControlPoint(self, cp, takeOverClamped):
    pass

  def onPlayerHealPoint(self, player, targetObj):
    pass

  def onPlayerRevived(self, victim, attacker):
    pass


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
      bf2.gameLogic.issueSquadOrder(g_team, 1, self.pos, self.squadOrder)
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
    self.squadLeaderSpawn_mission = SquadLeaderSpawn_Mission(self)
    self.captureHotel_mission = CaptureHotel_Mission(self)
    self.squadSystem_mission = SquadSystem_Mission(self)
    self.captureSquare_mission = CaptureSquare_Mission(self)
    self.captureRussianBase_mission = CaptureRussianBase_Mission(self)
    
  def onStart(self):
    Mission.onStart(self)

    bf2.gameLogic.setWorkingCombatArea("CombatArea_0_PvE_sql_basic", True)
    bf2.gameLogic.setWorkingCombatArea("CombatArea_1_PvE_sql_basic", False)
    bf2.gameLogic.setWorkingCombatArea("CombatArea_4_PvE_sql_basic", False)
    bf2.gameLogic.setWorkingCombatArea("CombatArea_5_PvE_sql_basic", False)
    bf2.gameLogic.setWorkingCombatArea("CombatArea_6_PvE_sql_basic", False)

    self.squadLeaderSpawn_mission.startMission()
    
  def onNotifyResult(self, subMission):
    Mission.onNotifyResult(self, subMission)
    if subMission.success:
      if subMission == self.squadLeaderSpawn_mission:
        self.squadLeaderSpawn_mission.stopMission()
        self.captureHotel_mission.startMission()
      elif subMission == self.captureHotel_mission:
        self.captureHotel_mission.stopMission()
        self.squadSystem_mission.startMission()
      elif subMission == self.squadSystem_mission:
        self.squadSystem_mission.stopMission()
        self.captureSquare_mission.startMission()
      elif subMission == self.captureSquare_mission:
        self.captureSquare_mission.stopMission()
        self.captureRussianBase_mission.startMission()
      elif subMission == self.captureRussianBase_mission:
        self.captureRussianBase_mission.stopMission()

    if self.squadLeaderSpawn_mission.isSuccess() and self.captureHotel_mission.isSuccess() and self.squadSystem_mission.isSuccess() and self.captureSquare_mission.isSuccess() and self.captureRussianBase_mission.isSuccess():
      host.sgl_endGame( g_team, bf2.VictoryType.FINISH_PVE, 0 )
      # score: mission success time bonus.
      time = bf2.gameLogic.getPlayTime()
      score = max(0, (600 - time) / 10)
      host.mission_success(g_player.index, score)
      

  def onPlayerSpawn(self, player, vehicle):
    global g_player
    if player.index == 1 or not player.isAIPlayer():
      # if player is respawned, update player's global variable.
      g_player = player

# Round 1.      
# Squad Leader Spawn Mission
class SquadLeaderSpawn_Mission(Mission):
  def __init__(self, parent):
    Mission.__init__(self, parent)

  def onStart(self):
    printHeader(self.__class__.__name__)
    global g_squadLeaderBotID

    Mission.onStart(self)

    ActiveAllSpawnPoint(False)
    ActiveSpawnPoint("spname_pve_sql_basic_0_user", True)

    g_squadLeaderBotID = host.console_run( "ai.addBot 2 spname_pve_sql_basic_0_lead" )  
    
    self.forPlayerRespawn_mission = ForPlayerRespawn_Mission(self)
    self.forPlayerRespawn_mission.startMission()

    self.moveToSquadLeader_mission = MoveToSquadLeader_Mission(self)

    squadLeaderPos = GetSpawnPointPosition("spname_pve_sql_basic_0_lead")
    bf2.gameLogic.issueSquadOrder(g_team, 1, squadLeaderPos, SOMove)

  def onPlayerSpawn(self, player, vehicle):
    printHeader(self.__class__.__name__)

  def onNotifyResult(self, subMission):
    printHeader(self.__class__.__name__)
    Mission.onNotifyResult(self, subMission)
    if subMission.success:
      if subMission == self.forPlayerRespawn_mission:
        self.forPlayerRespawn_mission.stopMission()
        self.moveToSquadLeader_mission.startMission()
      elif subMission == self.moveToSquadLeader_mission:
        self.moveToSquadLeader_mission.stopMission()

    if self.forPlayerRespawn_mission.isSuccess() and self.moveToSquadLeader_mission.isSuccess():
      self.onSuccess()

# for respawn
class ForPlayerRespawn_Mission(Mission):
  def __init__(self, parent):
    Mission.__init__(self, parent)
    self.firstSpawn = True

  def onStart(self):
    printHeader(self.__class__.__name__)
    Mission.onStart(self)

  def onPlayerSpawn(self, player, vehicle):
    printHeader(self.__class__.__name__)
    global g_player
    global g_botID6
    global g_squadLeaderBotID
    global g_botID0
    global g_botID1

    if player.index == g_player.index:
      if self.firstSpawn:
        host.console_run( "gameLogic.becomeSquadLeader 0" )
        host.console_run( "gameLogic.dropKit 0" )
        host.console_run( "gameLogic.artilleryMode 1" )
        host.console_run( "gameLogic.supplyMode 1" )
        host.console_run( "gameLogic.vehicleMode 1" )
        host.console_run( "renderer.drawSoldiers 0" )
        host.console_run( "gameLogic.sendKillEvent 0" )
        host.console_run( "gameLogic.muteSoldierSound 1" )
        host.console_run( "gameLogic.suicide" )

        host.console_run( "ai.removeBotBehaviour " + str(g_squadLeaderBotID) + " Fire")
        host.console_run( "ai.removeBotBehaviour " + str(g_squadLeaderBotID) + " Move")
        host.console_run( "ai.removeBotBehaviour " + str(g_squadLeaderBotID) + " MoveTo")
        host.console_run( "ai.removeBotBehaviour " + str(g_squadLeaderBotID) + " Avoid")
        global g_botID2
        global g_botID3
        global g_botID4
        global g_botID5
        global g_botID6

        g_botID0 = g_squadLeaderBotID
        g_botID1 = host.console_run( "ai.addBot 2 spname_pve_sql_basic_0_1" )          
        g_botID2 = host.console_run( "ai.addBot 2 spname_pve_sql_basic_0_2" )          
        g_botID3 = host.console_run( "ai.addBot 2 spname_pve_sql_basic_0_3" )          
        g_botID4 = host.console_run( "ai.addBot 2 spname_pve_sql_basic_0_4" )          
        g_botID5 = host.console_run( "ai.addBot 2 spname_pve_sql_basic_0_5" )          
        g_botID6 = host.console_run( "ai.addBot 2 spname_pve_sql_basic_0_6" )

        self.firstSpawn = False
        host.console_run( "gameLogic.toggleLocalFreeCamera 2" )
        host.console_run( "aiSettings.setCommanderEnabled 0" )
        bf2.gameLogic.sendInGameMissionInfoToFE(True, "ina_tut_mov_sql")
      else:
        host.console_run( "gameLogic.dropKit 1" )
        host.console_run( "gameLogic.sendKillEvent 1" )
        host.console_run( "gameLogic.muteSoldierSound 0" )
        host.console_run( "renderer.drawSoldiers 1" )
        self.onSuccess()
    else:
      host.console_run("ai.removeBotBehaviour " + str(player.index) + " Suicide")
    if str(player.index) == g_botID6:
      host.console_run( "gameLogic.toggleLocalFreeCamera 2" )
      host.console_run( "renderer.drawSoldiers 1" )
      host.sendEventToFE(EID_Explain_Tip_For_Squad_Training, Squad_Leader_Respawn_Tip, 0)

# move to squad leader
class MoveToSquadLeader_Mission(MoveArea_Mission):
  def __init__(self, parent):
    printHeader(self.__class__.__name__)
    squadLeaderPos = GetSpawnPointPosition("spname_pve_sql_basic_0_lead")
    print str(squadLeaderPos)
    MoveArea_Mission.__init__(self, parent, squadLeaderPos, 5, SOMove)

  def onStart(self):
    MoveArea_Mission.onStart(self)
    self.startTime = bf2.gameLogic.getPlayTime()

  def onTrigger(self, triggerId, cp, vehicle, enter, userData):
    printHeader(self.__class__.__name__)
    global g_player
    if g_player.getVehicle() == vehicle and enter == True and self.triggerId == triggerId:
      bf2.triggerManager.destroy(self.triggerId)
      # Score: move to squad leader.
      endTime = bf2.gameLogic.getPlayTime()
      score = 60 - min(endTime - self.startTime, 60)
      # revise score when squad leader spawn.
      if score == 59:
        score = 60
      host.mission_success(g_player.index, score)
      host.sendEventToFE(EID_Explain_Tip_For_Squad_Training, Hide_Tip, 0)
      bf2.gameLogic.sendInGameMissionInfoToFE(False, "ina_tut_mov_sql")
      self.onSuccess()

# Round 2.
# Capture Hotel CP Mission
class CaptureHotel_Mission(Mission):
  def __init__(self, parent):
    Mission.__init__(self, parent)

  def onStart(self):
    global g_bipodId0
    global g_bipodId1

    Mission.onStart(self)
    bf2.gameLogic.setWorkingCombatArea("CombatArea_0_PvE_sql_basic", False)
    bf2.gameLogic.setWorkingCombatArea("CombatArea_1_PvE_sql_basic", True)
    # reset spawn point 
    ActiveAllSpawnPoint(False)
    ActiveSpawnPoint("spname_pve_sql_basic_1_respawn", True)
    # squad Order
    self.pos = GetControlPointPosition("cpname_pve_sql_basic_03")
    if self.pos != None:
      bf2.gameLogic.issueSquadOrder(g_team, 1, self.pos, SOAttack)
    self.targetEffect = bf2.objectManager.spawnObject("ambstat_tutoarrow", self.pos)
    self.explainTipTimer = bf2.Timer(self.explainTip, 5, 0)

    host.console_run("gameLogic.noDamage 1")

    self.healPointScore = 10
    self.startTime = bf2.gameLogic.getPlayTime()
    self.remainCaptureCPTime = -1

    self.showCaptureCPTip = 1
    self.enemy_botID0 = -1
    self.enemy_botID1 = -1
    host.console_run( "ai.spawnBotIntoVehicle 1 " + str(g_bipodId0) )          
    host.console_run( "ai.spawnBotIntoVehicle 1 " + str(g_bipodId1) )
    bf2.gameLogic.sendInGameMissionInfoToFE(True, "ina_tut_mov_hcp")
    bf2.gameLogic.sendInGameMissionInfoToFE(True, "ina_tut_get_sqp")

  def onStop(self):
    Mission.onStop(self)

    if self.targetEffect:
      bf2.objectManager.destroyObject(self.targetEffect.getID())


  def explainTip(self, data):
    self.explainTipTimer.destroy()
    host.sendEventToFE(EID_Explain_Tip_For_Squad_Training, Squad_Leader_Order_Tip, GetControlPointID("cpname_pve_sql_basic_03"))

  def onPlayerKilled(self, victim, attacker, weapon, assists, object, activeItemIndex):
    global g_enemyTeam
    if victim.getTeam() == g_enemyTeam:
      host.console_run("ai.removeBot 1 " + str(victim.index))

  def onPlayerSpawn(self, player, vehicle):
    global g_enemyTeam
    host.console_run("ai.removeBotBehaviour " + str(player.index) + " Suicide")
    if player.getTeam() == g_enemyTeam:
      player.setSpottedTime()
      #host.console_run("ai.removeBotPassfind " + str(player.index))
      #host.console_run("ai.removeBotBehaviour " + str(player.index) + " Move")
      #host.console_run("ai.removeBotBehaviour " + str(player.index) + " MoveTo")
      #host.console_run("ai.removeBotBehaviour " + str(player.index) + " Avoid")
      if self.enemy_botID0 == -1:
        self.enemy_botID0 = player.index
      elif self.enemy_botID1 == -1:
        self.enemy_botID1 = player.index

  def onCPStatusChange(self, cp, top):
    printHeader(self.__class__.__name__)

    if cp.cp_getParam('name').lower() == "cpname_pve_sql_basic_03" and cp.cp_getParam('team') == g_team:
      self.addScore = 0
      if self.remainCaptureCPTime != -1:
        pcos = bf2.triggerManager.getObjects(cp.triggerId)
        for o in pcos:
          if not o: continue
          if o.getParent(): continue
          occupyingPlayers = o.getOccupyingPlayers()
          for p in occupyingPlayers:
            # only count first player in a vehicle
            if p != occupyingPlayers[0]: 
              continue
              
            if p.isAlive() and not p.isManDown():
              if not p.killed:
                if p.index == g_player.index:
                  self.addScore = 1

      tipId = Hotel_CP_Captured_Tip
      if self.addScore == 1:                
        # Score: capture Hotel CP
        currentTime = bf2.gameLogic.getPlayTime()
        score = max(0, self.remainCaptureCPTime - (currentTime - self.startCaptureCPTime))
        host.mission_success(g_player.index, score)
      else:
        tipId = Hotel_CP_Captured_By_Bot_Tip

      bf2.gameLogic.sendInGameMissionInfoToFE(False, "ina_tut_get_sap")
      bf2.gameLogic.sendInGameMissionInfoToFE(False, "ina_tut_get_hot")
      bf2.gameLogic.sendInGameMissionInfoToFE(False, "ina_tut_mov_hcp")
      bf2.gameLogic.sendInGameMissionInfoToFE(False, "ina_tut_get_sqp")
        
      host.console_run( "ai.removeBot 1 " + str(self.enemy_botID0) )
      host.console_run( "ai.removeBot 1 " + str(self.enemy_botID1) )

      host.sendEventToFE(EID_Explain_Tip_For_Squad_Training, tipId, 0)
      self.onSuccess()

  def onPlayerInControlPoint(self, cp, takeOverClamped):
    if cp.cp_getParam('name').lower() == "cpname_pve_sql_basic_03":
      insidePlayerTeam = 0
      insideLocalPlayer = 0
      pcos = bf2.triggerManager.getObjects(cp.triggerId)
      for o in pcos:
        if not o: continue
        if o.getParent(): continue
        occupyingPlayers = o.getOccupyingPlayers()
        for p in occupyingPlayers:
          # only count first player in a vehicle
          if p != occupyingPlayers[0]: 
            continue
            
          if p.isAlive() and not p.isManDown():
            if not p.killed:
              if p.getTeam() == g_team:
                insidePlayerTeam = 1
              if p.index == g_player.index:
                insideLocalPlayer = 1

      tipId = Capture_CP_Gauge_Tip
      if insideLocalPlayer == 0:
        tipId = Capture_CP_Gauge_By_Bot_Tip
      if self.showCaptureCPTip == 1 and insidePlayerTeam == 1:
        self.showCaptureCPTip = 0
        host.sendEventToFE(EID_Explain_Tip_For_Squad_Training, Hide_Tip, 0)
        host.sendEventToFE(EID_Explain_Tip_For_Squad_Training, tipId, 0)
        
      if self.remainCaptureCPTime == -1 and insideLocalPlayer == 1:
        if cp.cp_getParam('team') == g_enemyTeam:
          self.remainCaptureCPTime = int(15 + 15 * takeOverClamped)
        elif cp.cp_getParam('team') == 0:
          self.remainCaptureCPTime = int(15 * takeOverClamped)
        else:
          self.remainCaptureCPTime = 0
        self.startCaptureCPTime = bf2.gameLogic.getPlayTime()
        # Score: move to Hotel CP Area
        endTime = bf2.gameLogic.getPlayTime()
        score = max(0, 60 - min(endTime - self.startTime, 60))
        host.mission_success(g_player.index, score)

        bf2.gameLogic.sendInGameMissionInfoToFE(False, "ina_tut_mov_hcp")
        bf2.gameLogic.sendInGameMissionInfoToFE(True, "ina_tut_get_hot")
        bf2.gameLogic.sendInGameMissionInfoToFE(True, "ina_tut_get_sap")

  def onPlayerHealPoint(self, player, targetObj):
    if player.index == g_player.index:
      # Score: Heal Point
      host.mission_success(g_player.index, self.healPointScore)
      bf2.gameLogic.sendInGameMissionInfoToFE(False, "ina_tut_get_sqp")
      self.healPointScore = 0

  def onPlayerRevived(self, victim, attacker):
    print "onPlayerRevivied"
    if attacker == None or victim == None:
      return
    print str(attacker.index)
    print str(victim.index)
    if g_player != None and attacker.index == g_player.index:
      # Score: Heal Point
      host.mission_success(g_player.index, self.healPointScore)
      bf2.gameLogic.sendInGameMissionInfoToFE(False, "ina_tut_get_sqp")
      self.healPointScore = 0
  
# Round 3.
# Squad System
class SquadSystem_Mission(Mission):
  def __init__(self, parent):
    Mission.__init__(self, parent)

  def onStart(self):
    Mission.onStart(self)
    bf2.gameLogic.setWorkingCombatArea("CombatArea_1_PvE_sql_basic", False)
    bf2.gameLogic.setWorkingCombatArea("CombatArea_4_PvE_sql_basic", True)

    # reset spawn points
    ActiveAllSpawnPoint(False)
    ActiveSpawnPoint("spname_pve_sql_basic_04_1", True)
    
    self.moveToSquare_mission = MoveToSquare_Mission(self)
    self.orderToCaptureSquare_mission = OrderToCaptureSquare_Mission(self)

    self.moveToSquare_mission.startMission()

    self.prevCommanderOrderTipExplained = 0

  def onNotifyResult(self, subMission):
    printHeader(self.__class__.__name__)
    Mission.onNotifyResult(self, subMission)
    if subMission.success:
      if subMission == self.moveToSquare_mission:
        self.moveToSquare_mission.stopMission()
        self.orderToCaptureSquare_mission.startMission()
      elif subMission == self.orderToCaptureSquare_mission:
        self.orderToCaptureSquare_mission.stopMission()

    if self.moveToSquare_mission.isSuccess() and self.orderToCaptureSquare_mission.isSuccess():
      self.onSuccess()

  #def onCommanderOrder(self, pos, orderType):
    #if self.prevCommanderOrderTipExplained == 0:
      #host.sendEventToFE(EID_Explain_Tip_For_Squad_Training, Commander_Order_Tip, GetControlPointID("cpname_pve_sql_basic_05"))
      #self.prevCommanderOrderTipExplained = 1

# AI squad leader orders to capture square CP, and resigns squad leader when player moves a half distance.
class MoveToSquare_Mission(MoveArea_Mission):
  def __init__(self, parent):
    printHeader(self.__class__.__name__)
    cpPos = GetControlPointPosition("cpname_pve_sql_basic_04")
    MoveArea_Mission.__init__(self, parent, cpPos, 5, SOMove)

  def onStart(self):
    MoveArea_Mission.onStart(self)

    global g_botID0
    global g_botID1
    global g_botID2
    global g_botID3
    global g_botID4
    global g_botID5
    global g_botID6

    # clear squad order.
    host.console_run("ai.removeBotBehaviour " + str(g_botID0) + " Move")
    host.console_run("ai.removeBotBehaviour " + str(g_botID1) + " Move")
    host.console_run("ai.removeBotBehaviour " + str(g_botID2) + " Move")
    host.console_run("ai.removeBotBehaviour " + str(g_botID3) + " Move")
    host.console_run("ai.removeBotBehaviour " + str(g_botID4) + " Move")
    host.console_run("ai.removeBotBehaviour " + str(g_botID5) + " Move")
    host.console_run("ai.removeBotBehaviour " + str(g_botID6) + " Move")
    host.console_run("ai.removeBotBehaviour " + str(g_botID0) + " Suicide")
    host.console_run("ai.removeBotBehaviour " + str(g_botID1) + " Suicide")
    host.console_run("ai.removeBotBehaviour " + str(g_botID2) + " Suicide")
    host.console_run("ai.removeBotBehaviour " + str(g_botID3) + " Suicide")
    host.console_run("ai.removeBotBehaviour " + str(g_botID4) + " Suicide")
    host.console_run("ai.removeBotBehaviour " + str(g_botID5) + " Suicide")
    host.console_run("ai.removeBotBehaviour " + str(g_botID6) + " Suicide")

  def onTrigger(self, triggerId, cp, vehicle, enter, userData):
    printHeader(self.__class__.__name__)
    global g_team

    if vehicle.getTeam() == g_team and enter == True and self.triggerId == triggerId:
      #host.mission_success(1, score)
      host.console_run( "gameLogic.becomeSquadLeader 1" )
      host.console_run( "gameLogic.showSquadSystemInPveGame 1" )
      self.onSuccess()

# Player is squad leader. Player order to capture square CP
class OrderToCaptureSquare_Mission(Mission):
  def __init__(self, parent):
    printHeader(self.__class__.__name__)
    self.pos = GetControlPointPosition("cpname_pve_sql_basic_05")
    Mission.__init__(self, parent)

  def onStart(self):
    printHeader(self.__class__.__name__)
    bf2.gameLogic.sendInGameMissionInfoToFE(True, "ina_tut_get_sqr")
    #host.sendEventToFE(EID_Explain_Tip_For_Squad_Training, Commander_Order_Tip, GetControlPointID("cpname_pve_sql_basic_05"))
    self.explainTipTimer = bf2.Timer(self.explainTip, 1, 0)
    Mission.onStart(self)

    global g_botID0
    global g_botID1
    global g_botID2
    global g_botID3
    global g_botID4
    global g_botID5
    global g_botID6

    # clear squad order.
    host.console_run("ai.removeBotBehaviour " + str(g_botID0) + " Suicide")
    host.console_run("ai.removeBotBehaviour " + str(g_botID1) + " Suicide")
    host.console_run("ai.removeBotBehaviour " + str(g_botID2) + " Suicide")
    host.console_run("ai.removeBotBehaviour " + str(g_botID3) + " Suicide")
    host.console_run("ai.removeBotBehaviour " + str(g_botID4) + " Suicide")
    host.console_run("ai.removeBotBehaviour " + str(g_botID5) + " Suicide")
    host.console_run("ai.removeBotBehaviour " + str(g_botID6) + " Suicide")
  
  def onSquadOrder(self, team, squadId, pos, orderType, orderFrom):
    printHeader(self.__class__.__name__)
    global g_team
    dist2 = (pos[0] - self.pos[0]) * (pos[0] - self.pos[0]) + (pos[1] - self.pos[1]) * (pos[1] - self.pos[1]) + (pos[2] - self.pos[2]) * (pos[2] - self.pos[2])

    if team == g_team and dist2 < 100.0 and orderType == SOAttack:
      # Score: Local player orders to attack square CP.
      score = 0
      if orderFrom == 0:
        score = 10
      elif orderFrom == 1:
        score = 20
      elif orderFrom == 2:
        score = 30
      host.mission_success(g_player.index, score)

      bf2.gameLogic.sendInGameMissionInfoToFE(False, "ina_tut_get_sqr")

      host.sendEventToFE(EID_Explain_Tip_For_Squad_Training, Hide_Tip, 0)
      self.onSuccess()
  def explainTip(self, data):
    self.explainTipTimer.destroy()
    host.sendEventToFE(EID_Explain_Tip_For_Squad_Training, Commander_Order_Tip, GetControlPointID("cpname_pve_sql_basic_05"))
	
# Round 4.
# Capture Square CP.
class CaptureSquare_Mission(Mission):
  def __init__(self, parent):
    printHeader(self.__class__.__name__)
    Mission.__init__(self, parent)

  def onStart(self):
    printHeader(self.__class__.__name__)
    Mission.onStart(self)

    bf2.gameLogic.setWorkingCombatArea("CombatArea_4_PvE_sql_basic", False)
    bf2.gameLogic.setWorkingCombatArea("CombatArea_5_PvE_sql_basic", True)

    self.pos = GetControlPointPosition("cpname_pve_sql_basic_05")
    self.targetEffect = bf2.objectManager.spawnObject("ambstat_tutoarrow", self.pos)

    self.spawnAIBotsInSquare_mission = SpawnAIBotsInSquare_Mission(self)
    self.spawnAIBotsInSquare_mission.startMission()

    self.playerInSquareCP = 0
    self.remainCaptureCPTime = -1
    self.showCaptureCPTip = 1

    host.console_run("ai.removeBotBehaviour " + str(g_botID0) + " Suicide")
    host.console_run("ai.removeBotBehaviour " + str(g_botID1) + " Suicide")
    host.console_run("ai.removeBotBehaviour " + str(g_botID2) + " Suicide")
    host.console_run("ai.removeBotBehaviour " + str(g_botID3) + " Suicide")
    host.console_run("ai.removeBotBehaviour " + str(g_botID4) + " Suicide")
    host.console_run("ai.removeBotBehaviour " + str(g_botID5) + " Suicide")
    host.console_run("ai.removeBotBehaviour " + str(g_botID6) + " Suicide")

    bf2.gameLogic.sendInGameMissionInfoToFE(True, "ina_tut_get_tbl")
    
  def onPlayerSpawn(self, player, vehicle):
    global g_enemyTeam
    if player.getTeam() == g_enemyTeam:
      host.console_run("ai.removeBotBehaviour " + str(player.index) + " Move")
      host.console_run("ai.removeBotBehaviour " + str(player.index) + " Avoid")

  def onPlayerKilled(self, victim, attacker, weapon, assists, object, activeItemIndex):
    global g_enemyTeam
    if victim.getTeam() == g_enemyTeam:
      host.console_run("ai.removeBot 1 " + str(victim.index))

  def onStop(self):
    Mission.onStop(self)

    if self.targetEffect:
      bf2.objectManager.destroyObject(self.targetEffect.getID())

  def onCPStatusChange(self, cp, top):
    printHeader(self.__class__.__name__)

    print cp.cp_getParam('name').lower()
    print cp.cp_getParam('team')
    
    if cp.cp_getParam('name').lower() == "cpname_pve_sql_basic_05" and cp.cp_getParam('team') == g_team:
      self.addScore = 0
      if self.remainCaptureCPTime != -1:
        pcos = bf2.triggerManager.getObjects(cp.triggerId)
        for o in pcos:
          if not o: continue
          if o.getParent(): continue
          occupyingPlayers = o.getOccupyingPlayers()
          for p in occupyingPlayers:
            # only count first player in a vehicle
            if p != occupyingPlayers[0]: 
              continue
              
            if p.isAlive() and not p.isManDown():
              if not p.killed:
                if p.index == g_player.index:
                  self.addScore = 1

      tipId = Square_CP_Captured_Tip
      if self.addScore == 1:                
        # Score: Capture Square CP.
        currentTime = bf2.gameLogic.getPlayTime()
        score = max(0, self.remainCaptureCPTime - (currentTime - self.platerInSquareCPTime))
        host.mission_success(g_player.index, score)
      else:
        tipId = Square_CP_Captured_By_Bot_Tip
      bf2.gameLogic.sendInGameMissionInfoToFE(False, "ina_tut_get_tbl")

      # kill all AI Enemies
      global g_enemy_botID0
      global g_enemy_botID1
      global g_enemy_botID2
      global g_enemy_botID3
      global g_enemy_botID4
      global g_enemy_botID5
      global g_enemy_botID6
      global g_enemy_botID7
      host.console_run("ai.removeBot 1 " + str(g_enemy_botID0))
      host.console_run("ai.removeBot 1 " + str(g_enemy_botID1))
      host.console_run("ai.removeBot 1 " + str(g_enemy_botID2))
      host.console_run("ai.removeBot 1 " + str(g_enemy_botID3))
      host.console_run("ai.removeBot 1 " + str(g_enemy_botID4))
      host.console_run("ai.removeBot 1 " + str(g_enemy_botID5))
      host.console_run("ai.removeBot 1 " + str(g_enemy_botID6))
      host.console_run("ai.removeBot 1 " + str(g_enemy_botID7))

      if not self.spawnAIBotsInSquare_mission.isSuccess():
        self.spawnAIBotsInSquare_mission.stopMission()

      host.sendEventToFE(EID_Explain_Tip_For_Squad_Training, tipId, GetControlPointID("cpname_pve_sql_basic_06e"))
      self.onSuccess()

  def onNotifyResult(self, subMission):
    printHeader(self.__class__.__name__)
    Mission.onNotifyResult(self, subMission)
    if subMission.success:
      if subMission == self.spawnAIBotsInSquare_mission:
        self.spawnAIBotsInSquare_mission.stopMission()

  def onPlayerInControlPoint(self, cp, takeOverClamped):
    if cp.cp_getParam('name').lower() == "cpname_pve_sql_basic_05":
      insidePlayerTeam = 0
      insideLocalPlayer = 0
      pcos = bf2.triggerManager.getObjects(cp.triggerId)
      for o in pcos:
        if not o: continue
        if o.getParent(): continue
        occupyingPlayers = o.getOccupyingPlayers()
        for p in occupyingPlayers:
          # only count first player in a vehicle
          if p != occupyingPlayers[0]: 
            continue
            
          if p.isAlive() and not p.isManDown():
            if not p.killed:
              if p.getTeam() == g_team:
                insidePlayerTeam = 1
              if p.index == g_player.index:
                insideLocalPlayer = 1
      tipId = Ticket_Bleeding_Tip
      if insideLocalPlayer == 0:
        tipId = Ticket_Bleeding_By_Bot_Tip
      if self.showCaptureCPTip == 1 and insidePlayerTeam == 1:
        self.showCaptureCPTip = 0
        host.sendEventToFE(EID_Explain_Tip_For_Squad_Training, tipId, 0)
        
      if self.remainCaptureCPTime == -1 and insideLocalPlayer == 1:
        if cp.cp_getParam('team') == g_enemyTeam:
          self.remainCaptureCPTime = int(15 + 15 * takeOverClamped)
        elif cp.cp_getParam('team') == 0:
          self.remainCaptureCPTime = int(15 * takeOverClamped)
        else:
          self.remainCaptureCPTime = 0
        self.playerInSquareCP = 1
        self.platerInSquareCPTime = bf2.gameLogic.getPlayTime()

# When player's force inside of squad CP, spawn AI Enemies.
class SpawnAIBotsInSquare_Mission(MoveArea_Mission):
  def __init__(self, parent):
    cpPos = GetControlPointPosition("cpname_pve_sql_basic_05")
    MoveArea_Mission.__init__(self, parent, cpPos, 50, SOMove)

  def onStart(self):
    MoveArea_Mission.onStart(self)

  def onTrigger(self, triggerId, cp, vehicle, enter, userData):
    printHeader(self.__class__.__name__)
    global g_player

    print vehicle.getTeam()
    
    if vehicle.getTeam() == g_team:
      global g_enemy_botID0
      global g_enemy_botID1
      global g_enemy_botID2
      global g_enemy_botID3
      global g_enemy_botID4
      global g_enemy_botID5
      global g_enemy_botID6
      global g_enemy_botID7
      g_enemy_botID0 = host.console_run( "ai.addBot 1 spname_pve_sql_basic_05e_1" )          
      g_enemy_botID1 = host.console_run( "ai.addBot 1 spname_pve_sql_basic_05e_2" )          
      g_enemy_botID2 = host.console_run( "ai.addBot 1 spname_pve_sql_basic_05e_3" )          
      g_enemy_botID3 = host.console_run( "ai.addBot 1 spname_pve_sql_basic_05e_4" )          
      g_enemy_botID4 = host.console_run( "ai.addBot 1 spname_pve_sql_basic_05e_5" )          
      g_enemy_botID5 = host.console_run( "ai.addBot 1 spname_pve_sql_basic_05e_6" )          
      g_enemy_botID6 = host.console_run( "ai.addBot 1 spname_pve_sql_basic_05e_7" )
      g_enemy_botID7 = host.console_run( "ai.addBot 1 spname_pve_sql_basic_05e_8" )
      self.onSuccess()

# Round 5.
# Capture russian base. 
class CaptureRussianBase_Mission(Mission):
  def __init__(self, parent):
    Mission.__init__(self, parent)

  def onStart(self):
    Mission.onStart(self)
    host.console_run( "gameLogic.artilleryMode 2" )
    host.console_run( "gameLogic.supplyMode 1" )
    host.console_run( "gameLogic.vehicleMode 1" )

    bf2.gameLogic.setWorkingCombatArea("CombatArea_5_PvE_sql_basic", False)
    bf2.gameLogic.setWorkingCombatArea("CombatArea_6_PvE_sql_basic", True)

    # reset spawn points
    ActiveAllSpawnPoint(False)
    ActiveSpawnPoint("cpname_pve_sql_basic_06e", True)

    self.pos = GetControlPointPosition("cpname_pve_sql_basic_06e")
    self.targetEffect = bf2.objectManager.spawnObject("ambstat_tutoarrow", self.pos)

    self.startTime = bf2.gameLogic.getPlayTime()
    self.artilleryFiredScore = 10
    self.playerInRussianBase = 0
    self.remainCaptureCPTime = -1
    
    global g_enemy_botID0
    global g_enemy_botID1
    global g_enemy_botID2
    global g_enemy_botID3
    global g_enemy_botID4
    global g_enemy_botID5
    global g_enemy_botID6
    global g_enemy_botID7
    g_enemy_botID0 = host.console_run( "ai.addBot 1 spname_pve_sql_basic_06e_1" )          
    g_enemy_botID1 = host.console_run( "ai.addBot 1 spname_pve_sql_basic_06e_2" )          
    g_enemy_botID2 = host.console_run( "ai.addBot 1 spname_pve_sql_basic_06e_3" )          
    g_enemy_botID3 = host.console_run( "ai.addBot 1 spname_pve_sql_basic_06e_4" )          
    g_enemy_botID4 = host.console_run( "ai.addBot 1 spname_pve_sql_basic_06e_5" )          
    g_enemy_botID5 = host.console_run( "ai.addBot 1 spname_pve_sql_basic_06e_6" )          
    g_enemy_botID6 = host.console_run( "ai.addBot 1 spname_pve_sql_basic_06e_7" )
    g_enemy_botID7 = host.console_run( "ai.addBot 1 spname_pve_sql_basic_06e_8" )

    bf2.gameLogic.sendInGameMissionInfoToFE(True, "int_tut_get_rus")
    # set mission text to artillery fire
    bf2.gameLogic.sendInGameMissionInfoToFE(False, "")

  def onStop(self):
    Mission.onStop(self)

    if self.targetEffect:
      bf2.objectManager.destroyObject(self.targetEffect.getID())

  def onCPStatusChange(self, cp, top):
    printHeader(self.__class__.__name__)

    if cp.cp_getParam('name').lower() == "cpname_pve_sql_basic_06e" and cp.cp_getParam('team') == g_team:
      self.addScore = 0
      if self.remainCaptureCPTime != -1:
        pcos = bf2.triggerManager.getObjects(cp.triggerId)
        for o in pcos:
          if not o: continue
          if o.getParent(): continue
          occupyingPlayers = o.getOccupyingPlayers()
          for p in occupyingPlayers:
            # only count first player in a vehicle
            if p != occupyingPlayers[0]: 
              continue
              
            if p.isAlive() and not p.isManDown():
              if not p.killed:
                if p.index == g_player.index:
                  self.addScore = 1

      if self.addScore == 1:                
        # Score: Capture Russian base.
        currentTime = bf2.gameLogic.getPlayTime()
        score = max(0, self.remainCaptureCPTime - (currentTime - self.playerInRussianBaseTime))
        host.mission_success(g_player.index, score)

      bf2.gameLogic.sendInGameMissionInfoToFE(False, "int_tut_get_rus")

      # kill all AI Enemies
      global g_enemy_botID0
      global g_enemy_botID1
      global g_enemy_botID2
      global g_enemy_botID3
      global g_enemy_botID4
      global g_enemy_botID5
      global g_enemy_botID6
      global g_enemy_botID7
      host.console_run("ai.removeBot 1 " + str(g_enemy_botID0))
      host.console_run("ai.removeBot 1 " + str(g_enemy_botID1))
      host.console_run("ai.removeBot 1 " + str(g_enemy_botID2))
      host.console_run("ai.removeBot 1 " + str(g_enemy_botID3))
      host.console_run("ai.removeBot 1 " + str(g_enemy_botID4))
      host.console_run("ai.removeBot 1 " + str(g_enemy_botID5))
      host.console_run("ai.removeBot 1 " + str(g_enemy_botID6))
      host.console_run("ai.removeBot 1 " + str(g_enemy_botID7))

      host.sendEventToFE(EID_Explain_Tip_For_Squad_Training, Hide_Tip, 0)
      self.onSuccess()

  def onPlayerKilled(self, victim, attacker, weapon, assists, object, activeItemIndex):
    global g_enemyTeam
    if victim.getTeam() == g_enemyTeam: #and weapon.templateName == "usart_lw155_barrel":
      host.console_run("ai.removeBot 1 " + str(victim.index))
    

  def onPlayerSpawn(self, player, vehicle):
    global g_enemyTeam
    if player.getTeam() == g_enemyTeam:
      host.console_run("ai.removeBotPassfind " + str(player.index))
      host.console_run("ai.removeBotBehaviour " + str(player.index) + " MoveTo")
      host.console_run("ai.removeBotBehaviour " + str(player.index) + " Avoid")

  def onArtilleryFired(self, pos):
    printHeader(self.__class__.__name__)
    host.console_run( "gameLogic.artilleryMode 0" )
    # Score: Artillery Fired.
    host.mission_success(g_player.index, self.artilleryFiredScore)
    self.artilleryFiredScore = 0

    bf2.gameLogic.sendInGameMissionInfoToFE(False, "")

  def onPlayerInControlPoint(self, cp, takeOverClamped):
    if cp.cp_getParam('name').lower() == "cpname_pve_sql_basic_06e":
      insidePlayerTeam = 0
      insideLocalPlayer = 0
      pcos = bf2.triggerManager.getObjects(cp.triggerId)
      for o in pcos:
        if not o: continue
        if o.getParent(): continue
        occupyingPlayers = o.getOccupyingPlayers()
        for p in occupyingPlayers:
          # only count first player in a vehicle
          if p != occupyingPlayers[0]: 
            continue
            
          if p.isAlive() and not p.isManDown():
            if not p.killed:
              if p.getTeam() == g_team:
                insidePlayerTeam = 1
              if p.index == g_player.index:
                insideLocalPlayer = 1
      
      if self.remainCaptureCPTime == -1 and insideLocalPlayer == 1:
        if cp.cp_getParam('team') == g_enemyTeam:
          self.remainCaptureCPTime = int(15 + 15 * takeOverClamped)
        elif cp.cp_getParam('team') == 0:
          self.remainCaptureCPTime = int(15 * takeOverClamped)
        else:
          self.remainCaptureCPTime = 0
        self.playerInRussianBase = 1
        self.playerInRussianBaseTime = bf2.gameLogic.getPlayTime()
    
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
  print("onMissionVehicleFullRepaired")
  for activeMission in activeMissions:
    activeMission.onVehicleFullRepaired(object, attPlayer)

# handle onMissionTrigger
def onMissionTrigger(triggerId, cp, vehicle, enter, userData):
  setIndentHeader()
  print("onMissionTrigger")
  for activeMission in activeMissions:
    activeMission.onTrigger(triggerId, cp, vehicle, enter, userData)

# handle onMissionPlayerDeath
def onMissionPlayerDeath(victim, vehicle):
  setIndentHeader()
  print("onMissionPlayerDeath")
  for activeMission in activeMissions:
    activeMission.onPlayerDeath(victim, vehicle)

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

# GetControlPointPosition
def GetControlPointPosition(controlPointName):
  global g_controlPoints
  for controlPoint in g_controlPoints:
    if controlPoint.getName() == controlPointName:
      return controlPoint.getPosition()
  print("no control point position : " + controlPointName)
  return None

# GetControlPointID
def GetControlPointID(controlPointName):
  global g_controlPoints
  for controlPoint in g_controlPoints:
    if controlPoint.getName() == controlPointName:
      print("!!!")
      return controlPoint.cp_getParam('id')
  print("no control point id : " + controlPointName)
  return None

# GetSpawnPointPosition
def GetSpawnPointPosition(spawnPointName):
  global g_allSpawnPoints
  for spawnPoint in g_allSpawnPoints:
    if spawnPoint.getName() == spawnPointName:
      return spawnPoint.getPosition()
  print("no spawn point position : " + spawnPointName)
  return None

# GetMissionPointPosition
def GetMissionPointPosition(missionPointName):
  global g_allMissionPoints
  for missionPoint in g_allMissionPoints:
    if missionPoint.getName() == missionPointName:
      return missionPoint.getPosition()
  print("no mission point position : " + missionPointName)      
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

# squad order
def onSquadOrder(team, squadId, pos, orderType, orderFrom):
  onMissionSquadOrder(team, squadId, pos, orderType, orderFrom)

def onMissionSquadOrder(team, squadId, pos, orderType, orderFrom):
  setIndentHeader()
  print("onMissionSquadOrder")
  for activeMission in activeMissions:
    activeMission.onSquadOrder(team, squadId, pos, orderType, orderFrom)

# commander oder
def onCommanderOrder(pos, orderType):
  onMissionCommanderOrder(pos, orderType)

def onMissionCommanderOrder(pos, orderType):
  setIndentHeader()
  print("onMissionCommanderOrer")
  for activeMission in activeMissions:
    activeMission.onCommanderOrder(pos, orderType)

# artillery Accept
def onArtilleryFired(pos):
  onMissionArtilleryFired(pos)

def onMissionArtilleryFired(pos):
  setIndentHeader()
  print("onMissionArtilleryFired")
  for activeMission in activeMissions:
    activeMission.onArtilleryFired(pos)

# LocalPlayer In ControlPoint
def onPlayerInControlPoint(cp, takeOverClamped):
  onMissionPlayerInControlPoint(cp, takeOverClamped)

def onMissionPlayerInControlPoint(cp, takeOverClamped):
  for activeMission in activeMissions:
    activeMission.onPlayerInControlPoint(cp, takeOverClamped)

# Player Heal Point
def onPlayerHealPoint(player, targetObj):
  onMissionPlayerHealPoint(player, targetObj)

def onMissionPlayerHealPoint(player, targetObj):
  for activeMission in activeMissions:
    activeMission.onPlayerHealPoint(player, targetObj)

