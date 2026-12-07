import sys
import random
from Queue import Queue

g_StartSP = "spname_pve_basic_16_5_medic_startpoint_1"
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

# Kit Type
KTE_ASSAULT = 0
KTE_MEDIC = 1
KTE_ENGINEER = 2
KTE_AT = 3
KTE_SNIPER = 4
KTE_SPECOPS = 5
KTE_SUPPORT = 6

# Python Event ID
PE_Damage = 0
PE_Destroy = 1
PE_Repair = 2
PE_Spawn = 3
PE_NoAmmo = 4
PE_RefillAmmo = 5

#round_mission = None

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
g_allObjectSpawners = {}
g_allSpawnPoints = {} 
g_allMissionPoints = {} 
g_missionID = 0
g_localPlayer = None

g_rootFrame = None

g_lastKit = None
g_spawnedObjects = {}

g_allCombatArea = [
  'CombatArea_PvE_Basic_16_BasicStart',
  'CombatArea_123_PvE_Basic_16_medic',
  'CombatArea_PvE_Basic_16_AT_01',
  'CombatArea_PvE_Basic_16_AT_02',
  'CombatArea_PvE_Basic_16_AT_03',
  'CombatArea_PvE_Basic_16_AT_04',
  'CombatArea_PvE_Basic_16_Sniper_01',
  'CombatArea_PvE_Basic_Sniper',
  'CombatArea_PvE_Basic_16_multi01',
  'CombatArea_PvE_Basic_16_multi02',
  'CombatArea_262_PvE_eng_16_01',
  'CombatArea_262_PvE_eng_16_02',
  'CombatArea_262_PvE_eng_16_03',
  'CombatArea_262_PvE_eng_16_04'
]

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
  global activeMissions, g_allObjectSpawners, g_allSpawnPoints, g_allMissionPoints
  global g_missionID, g_localPlayer, g_rootFrame, g_lastKit, g_spawnedObjects
  g_step = 0
  g_controlPoints = []
  g_team = 2
  g_enemyTeam = 1
  g_firstSpawn = 1
  g_deathCount = 0
  activeMissions = []
  g_allObjectSpawners = {}
  g_allSpawnPoints = {}
  g_allMissionPoints = {}
  g_missionID = 0
  g_localPlayer = None
  g_rootFrame = None
  g_lastKit = None
  g_spawnedObjects = {}
  if g_debug: print "gpm_pve_basic_easy init()"
  host.registerGameStatusHandler(onGameStatusChanged)
  if host.sgl_getIsAIGame() == 1:
    host.sh_setEnableCommander(1)
  else:
    host.sh_setEnableCommander(1)
    
  host.registerHandler('TimeLimitReached', onTimeLimitReached, 1)
  host.registerHandler('VehicleSpawn', onVehicleSpawned)

  print "gpm_pve_basic_easy.py initialized"

def deinit():
  if g_debug: print "gpm_pve_basic_easy deinit()"
  bf2.triggerManager.destroyAllTriggers()
  global g_controlPoints
  g_controlPoints = []

  host.unregisterGameStatusHandler(onGameStatusChanged)
  host.unregisterHandler('VehicleSpawn', onVehicleSpawned)

  host.unregisterHandler('MissionCompleted', onMissionCompleted, 1) 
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
  host.unregisterHandler('DropKit', onDropKit)
  host.unregisterHandler('VehicleNoAmmo', onNoAmmo)
  host.unregisterHandler('VehicleDamage', onVehicleDamage)
  host.unregisterHandler('VehicleDestroyed', onVehicleDestroyed)
  host.unregisterHandler('VehicleFullRepaired', onVehicleFullRepaired)
  host.unregisterHandler('PlayerHealPoint', onPlayerHealPoint)
  host.unregisterHandler('PlayerGiveAmmoPoint', onPlayerGiveAmmoPoint)
  host.unregisterHandler('PlayerAmmoRefilled', onPlayerAmmoRefilled)

  host.unregisterHandler('ShowNeedRefillAmmoMessage', onShowNeedRefillAmmoMessage)
  host.unregisterHandler('ShowWeaponOverHeatMessage', onShowWeaponOverHeatMessage)
  host.unregisterHandler('PlayerHealed', onPlayerHealed)
  host.unregisterHandler('PlayerAmmoReplenished', onPlayerAmmoReplenished)
  host.unregisterHandler('PostFire', onPostFire)
  host.unregisterHandler('CombatAreaLeftEntered', onCombatAreaLeftEntered)
  
  if g_debug: print "gpm_pve_basic_easy.py uninitialized"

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
    host.registerHandler('MissionCompleted', onMissionCompleted)  

    # player events
    host.registerHandler('PlayerDeath', onPlayerDeathCQ)
    host.registerHandler('PlayerKilled', onPlayerKilledCQ)
    host.registerHandler('PlayerRevived', onPlayerRevived)
    host.registerHandler('PlayerSpawn', onPlayerSpawn)
    host.registerHandler('EnterVehicle', onEnterVehicle)
    host.registerHandler('ExitVehicle', onExitVehicle)

    host.registerHandler('PickupKit', onPickupKit)
    host.registerHandler('DropKit', onDropKit)
    host.registerHandler('VehicleNoAmmo', onNoAmmo)
    host.registerHandler('VehicleDamage', onVehicleDamage)
    host.registerHandler('VehicleDestroyed', onVehicleDestroyed)
    host.registerHandler('VehicleFullRepaired', onVehicleFullRepaired)
    host.registerHandler('PlayerHealPoint', onPlayerHealPoint)
    host.registerHandler('PlayerGiveAmmoPoint', onPlayerGiveAmmoPoint)
    host.registerHandler('PlayerAmmoRefilled', onPlayerAmmoRefilled)

    host.registerHandler('ShowNeedRefillAmmoMessage', onShowNeedRefillAmmoMessage)
    host.registerHandler('ShowWeaponOverHeatMessage', onShowWeaponOverHeatMessage)
    host.registerHandler('PlayerHealed', onPlayerHealed)
    host.registerHandler('PlayerAmmoReplenished', onPlayerAmmoReplenished)
    host.registerHandler('PostFire', onPostFire)
    host.registerHandler('CombatAreaLeftEntered', onCombatAreaLeftEntered)

    if g_debug: print "PVE_basic_easy gamemode initialized."
    
    print("init end")

  elif status == bf2.GameStatus.Ending:
    if g_debug: print "Ending"

  elif status == bf2.GameStatus.StartCountDown:
    #if g_debug: print "Execute( gameLogic.useTicketRule 0 )"
    #host.console_run( "gameLogic.useTicketRule 0" )
    if g_debug: print "Execute( aiSettings.setAutoSpawnBots 0 )"
    host.console_run( "aiSettings.setAutoSpawnBots 0" )
    
    
    # gather all object spawners and all spawn points

    objectSpawners = bf2.objectManager.getObjectsOfType('dice.hfe.world.ObjectTemplate.ObjectSpawner')
    g_allObjectSpawners = dict(zip(map(lambda _: _.getName(), objectSpawners), objectSpawners))
    for name in g_allObjectSpawners.keys():
      print name

    spawnPoints = bf2.objectManager.getObjectsOfType('dice.hfe.world.ObjectTemplate.SpawnPoint')
    g_allSpawnPoints = dict(zip(map(lambda _: _.getName(), spawnPoints), spawnPoints))
    for name in g_allSpawnPoints.keys():
      print name
    
    missionPoints = bf2.objectManager.getObjectsOfType('dice.hfe.world.ObjectTemplate.MissionPoint')
    g_allMissionPoints = dict(zip(map(lambda _: _.getName(), missionPoints), missionPoints))
    for name in g_allMissionPoints.keys():
      print name
      
    # initialize spawn point
    for spawnPoint in g_allSpawnPoints.values():
      spawnPoint.spawnPoint_setParam('active', False)
    
    _ensureTrainingLocalTeam()
    global g_StartSP
    ActiveSpawnPoint(g_StartSP, True)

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
    
def onMissionCompleted(arg):
  print("onMissionCompleted")
  host.sgl_endGame( g_team, bf2.VictoryType.FINISH_PVE, 0 )

def onNoAmmo(player, object):
  print("onNoAmmo : " + object.templateName)
  onMissionNoAmmo(player, object)
  
def onVehicleDamage(attacker, object, damage):
  print("onVehicleDamage : " + object.templateName)
  onMissionVehicleDamage(attacker, object, damage)

def onVehicleDestroyed( object, attacker ):
  print("onVehicleDestroyed : " + object.templateName)
  onMissionVehicleDestroyed(object, attacker)

def onVehicleSpawned( vehicle, spawner ):
  print("onVehicleSpawned : " + vehicle.templateName + " by " + spawner.getName())
    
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

  if top: cp.flagPosition = Top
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

# set player kit
def setPlayerKit(player, kitname):
  print 'setPlayerKit'
  global g_lastKit
  g_lastKit = kitname
  player.setKit(bf2.objectManager.spawnObject(kitname, (0.0, 0.0, 0.0)))

# handle onPlayerRevived
def onPlayerRevived(victim, attacker):
  print("onPlayerRevived")

  # update flag takeover status if victim was in a CP radius
  victim.killed = False
  
  cp = getOccupyingCP(victim)
  if cp != None:
    onCPTrigger(-1, cp, victim.getVehicle(), True, None)
  else: 
    victim.setIsInsideCP(False)
    
  onMissionPlayerRevived(victim, attacker)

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

    setPlayerKit(player, 'us_tut_medic_5')
    setIndentHeader()
    
    global round_mission
    round_mission = Round_Mission(None)
    round_mission.startMission()
   
  if g_localPlayer != None and player.index == g_localPlayer.index:
    player.getVehicle().setPythonGLComp(PE_NoAmmo) 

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
  onMissionPickupKit(player, item)

def onDropKit(player, item):
  bf2.objectManager.destroyObject(item.getID())
  onMissionDropKit(player, item)
  
def onVehicleFullRepaired(object, attPlayer):
  onMissionVehicleFullRepaired(object, attPlayer)
  
def onPlayerHealPoint(player, object):
  print("onPlayerHealPoint")
  onMissionPlayerHealPoint(player, object)

def onPlayerGiveAmmoPoint(player, object):
  print("onPlayerGiveAmmoPoint")
  onMissionPlayerGiveAmmoPoint(player, object)
  
def onPlayerAmmoRefilled(player, object):
  print("onPlayerAmmoRefilled")
  onMissionPlayerAmmoRefilled(player, object)

def onShowNeedRefillAmmoMessage(showMessage):
  onMissionShowNeedRefillAmmoMessage(showMessage)

def onShowWeaponOverHeatMessage(showMessage):
  onMissionShowWeaponOverHeatMessage(showMessage)

def onPlayerHealed(attPlayer, occPlayer):
  onMissionPlayerHealed(attPlayer, occPlayer)

def onPlayerAmmoReplenished(attPlayer, recPlayer):
  onMissionPlayerAmmoReplenished(attPlayer, recPlayer)

def onPostFire(player):
  print("onPostFire")
  onMissionPostFire(player)

def onCombatAreaLeftEntered(inside):
  print("onCombatAreaLeftEntered")
  onMissionCombatAreaLeftEntered(inside)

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
  
def getVectorDistance2D(pos1, pos2):
  diffVec = [0.0, 0.0, 0.0]
  diffVec[0] = math.fabs(pos1[0] - pos2[0])
  diffVec[2] = math.fabs(pos1[2] - pos2[2])

  return math.sqrt(diffVec[0] * diffVec[0] + diffVec[2] * diffVec[2])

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
# if comments != None:
#   printIndent(cname + "::" + sys._getframe(1).f_code.co_name + " <" + comments + ">")
# else:
#   printIndent(cname + "::" + sys._getframe(1).f_code.co_name)
  
def notifyResult():
  print("###Success All Missions###")

def AllocateNewMissionID():
  global g_missionID
  g_missionID += 1
  return g_missionID

def spawnObjectAtMissionPoint(templateName, mpName, objName = None, relPos = (0, 0, 0)):
  global g_spawnedObjects
  if objName == None :
    objName = mpName
  if g_spawnedObjects.has_key(objName):
    return g_spawnedObjects[objName]
  mp = GetMissionPoint(mpName)
  obj = bf2.objectManager.spawnObject(templateName, tuple(map(lambda x,y: x+y, mp.getPosition(), relPos)))
  obj.setRotation(mp.getRotation())
  g_spawnedObjects[objName] = obj
  return obj

def destroySpawnedObject(objName):
  global g_spawnedObjects
  if g_spawnedObjects.has_key(objName):
    obj = g_spawnedObjects.pop(objName)
    bf2.objectManager.destroyObject(obj.getID())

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
    self.squadOrderPosition = []
    self.supplyPosition = None
    self.targetEffectsPosition = []
    self.targetEffects = []
    self.targetEffectDestroyed = []
    self.supplyTargetEffect = None
    self.squadOrderIssued = 0
    self.initialized = 1
    self.updateTimer = None
    self.messageQueue = Queue()
    self.lastMessage = None

  def showLastMessage(self):
    q = Queue()
    if self.lastMessage != None:
      if self.lastMessage[2] is not 0 and self.updateTimer is not None:
        delta = self.updateTimer.getTime() - host.timer_getWallTime()
        q.put_nowait((self.lastMessage[0], self.lastMessage[1], delta))
        self.updateTimer.destroy()
        self.updateTimer = None
      else:
        q.put_nowait(self.lastMessage)
    while not self.messageQueue.empty():
      q.put_nowait(self.messageQueue.get_nowait())
    self.messageQueue = q
    self.updateMessage()

  def messageQueueIsEmpty(self):
    return self.messageQueue.empty()

  def delSupplyPosition(self):
    self.supplyPosition = None
    self.updateMessage()

  def localPlayerSpawned(self):
    printHeader(self.__class__.__name__)
    self.supplyNeeds = 0
    self.weaponHeats = 0
    self.showLastMessage()

  def onPickupKit(self):
    self.supplyNeeds = 0
    self.weaponHeats = 0
    self.showLastMessage()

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

  def setHelp(self, helpText, args = '', duration = 0, forceQueueEmpty = False):
    printHeader(self.__class__.__name__)
    if forceQueueEmpty:
        self.messageQueue = Queue()
        if self.updateTimer != None:
            self.updateTimer.destroy()
            self.updateTimer = None
    self.messageQueue.put_nowait((helpText, args, duration));
    self.updateMessage()

  def onUpdate(self, data):
    printHeader(self.__class__.__name__)
    self.updateTimer.destroy()
    self.updateTimer = None
    self.updateMessage()
                        
  def updateMessage(self):
    printHeader(self.__class__.__name__)
    if self.updateTimer == None and not self.messageQueue.empty():
        msg = self.messageQueue.get_nowait()
        self.lastMessage = msg
        bf2.gameLogic.showHelp(msg[0], msg[1])
        if msg[2] != 0:
          self.updateTimer = bf2.Timer(self.onUpdate, msg[2], 0)

# Mission
class Mission(object):
  def __init__(self, parent):
    self.id = AllocateNewMissionID()
    printHeader(self.__class__.__name__, " #ID : " + str(self.id))
    self.parent = parent
    self.success = False
    self.working = False
    self.missionText = ""
    self.supplyNeeds = 0
    self.weaponHeats = 0
    self.missionTextManager = MissionMessageManager(None)
    self.nextMission = None
    self.eventHandler = {}
    self.combatArea = []

  def handleEvent(self, eventName, *arg):
    try:
      map(lambda _: _(self, *arg), self.eventHandler[eventName])
      print 'handleEvent ' + eventName
    except KeyError:
      pass

  def addEventHandler(self, eventName, handler):
    if not self.eventHandler.has_key(eventName):
      self.eventHandler[eventName] = []
    self.eventHandler[eventName].append(handler)

  def setMissionText(self, missionText, missionTextArgs = ""):
    self.missionText = missionText
    self.missionTextArgs = missionTextArgs
    printHeader(self.__class__.__name__, self.missionText)

  def onStart(self):
    printHeader(self.__class__.__name__, self.missionText + " #ID : " + str(self.id))
    if len(self.missionText) != 0: 
      bf2.gameLogic.sendInGameMissionInfoToFE(True, self.missionText, self.missionTextArgs)

    self.working = True
    self.startPlayTime = bf2.gameLogic.getPlayTime()
    if len(self.combatArea) != 0:
      map(lambda _: bf2.gameLogic.setWorkingCombatArea(_, False), g_allCombatArea)
      map(lambda _: bf2.gameLogic.setWorkingCombatArea(_, True), self.combatArea)
    
    self.handleEvent('onStart')

  def onStop(self):
    printHeader(self.__class__.__name__, self.missionText + " #ID : " + str(self.id))
    
    self.working = False
    self.endPlayTime = bf2.gameLogic.getPlayTime()  

    if self.isSuccess():
      self.onSuccessBonus()
    
    if len(self.missionText) != 0: 
      bf2.gameLogic.sendInGameMissionInfoToFE(False, self.missionText, self.missionTextArgs)
    
    self.handleEvent('onStop')

  def notifyResult(self, success):
    if success:
      printHeader(self.__class__.__name__, "<success> to " + self.parent.__class__.__name__)
    else:
      printHeader(self.__class__.__name__, "<failure> to " + self.parent.__class__.__name__)
    self.success = success
    
    if self.parent:
      self.parent.onNotifyResult(self)
    else:
      self.stopMission()
    
  def isSuccess(self):
    if self.success:
      return True
    else:
      return False
    
  def isWorking(self):
    if self.working:
      return True
    else:
      return False

  def onNotifyResult(self, subMission):
    if subMission.success:
      printHeader(self.__class__.__name__,  "<success> by " + subMission.__class__.__name__)
    else:
      printHeader(self.__class__.__name__,  "<failure> by " + subMission.__class__.__name__)
    self.handleEvent('onNotifyResult', subMission)
      
  def onSuccessBonus(self):
    pass

  def startMission(self):
    printHeader(self.__class__.__name__)
    activeMissions.append(self)
    self.onStart()

  def stopMission(self):
    printHeader(self.__class__.__name__)
    activeMissions.remove(self)
    self.onStop()

  # handle onPickupkit
  def onPickupKit(self, player, item):
    printHeader(self.__class__.__name__)
    self.handleEvent('onPickupKit', player, item)

  def onDropKit(self, player, item):
    printHeader(self.__class__.__name__)
    self.handleEvent('onDropKit', player, item)

  # handle onPlayerDeath
  def onPlayerDeath(self, victim):
    printHeader(self.__class__.__name__)
    self.handleEvent('onPlayerDeath', victim)

  # handle onPlayerKilled
  def onPlayerKilled(self, victim, attacker, weapon, assists, object, activeItemIndex):
    printHeader(self.__class__.__name__)
    if victim.index == g_localPlayer.index:
      global g_lastKit
      GetSpawnPoint(g_StartSP).setPosition(victim.getVehicle().getPosition())
      g_lastKit = victim.getKit().templateName
    self.handleEvent('onPlayerKilled', victim, attacker, weapon, assists, object, activeItemIndex)

  # handle onPlayerHealPoint
  def onPlayerHealPoint(self, player, object):
    printHeader(self.__class__.__name__)
    self.handleEvent('onPlayerHealPoint', player, object)

  # handle onPlayerGiveAmmoPoint
  def onPlayerGiveAmmoPoint(self, player, object):
    printHeader(self.__class__.__name__)
    self.handleEvent('onPlayerGiveAmmoPoint', player, object)
    
  def onPlayerAmmoRefilled(self, player, object):
    printHeader(self.__class__.__name__)
    self.handleEvent('onPlayerAmmoRefilled', player, object)

  # handle onPlayerRevived
  def onPlayerRevived(self, victim, attacker):
    printHeader(self.__class__.__name__)
    self.handleEvent('onPlayerRevived', victim, attacker)
  
  # handle onVehicleSpawned
  def onVehicleSpawned(self, vehicle, spawner):
    printHeader(self.__class__.__name__)
    self.handleEvent('onVehicleSpawned', vehicle, spawner)
  
  # handle onNoAmmo
  def onNoAmmo(self, player, object):
    printHeader(self.__class__.__name__)
    self.handleEvent('onNoAmmo', player, object)
  
  # handle onVehicleDamage
  def onVehicleDamage(self, attacker, object, damage):
    printHeader(self.__class__.__name__)
    self.handleEvent('onVehicleDamage', attacker, object, damage)
  
  # handle onVehicleDestroyed
  def onVehicleDestroyed(self, object, attacker):
    printHeader(self.__class__.__name__)
    self.handleEvent('onVehicleDestroyed', object, attacker)

  # handle onVehicleFullRepaired
  def onVehicleFullRepaired(self, object, attPlayer):
    printHeader(self.__class__.__name__)
    self.handleEvent('onVehicleFullRepaired', object, attPlayer)
  
  # handle onTrigger
  def onTrigger(self, triggerId, cp, vehicle, enter, userData):
    printHeader(self.__class__.__name__)
    self.handleEvent('onTrigger', triggerId, cp, vehicle, enter, userData)
    
  # handle onCPStatusChange
  def onCPStatusChange(self, cp, top):
    printHeader(self.__class__.__name__)
    self.handleEvent('onCPStatusChange', cp, top); 
  
  # handle onPlayerSpawn
  def onPlayerSpawn(self, player, vehicle):
    printHeader(self.__class__.__name__)
    global g_lastKit, g_localPlayer
    if player == g_localPlayer:
      setPlayerKit(player, g_lastKit)
    print("player : " + player.getName() + " <" + str(player.index) + ">" + " vehicle : " + vehicle.templateName + " kitType : " + str(player.getKitType()))
    self.handleEvent('onPlayerSpawn', player, vehicle)
    
  # handle onEnterVehicle
  def onEnterVehicle(self, player, vehicle):
    printHeader(self.__class__.__name__)
    self.handleEvent('onEnterVehicle', player, vehicle)

  # handle onExitVehicle
  def onExitVehicle(self, player, vehicle):
    printHeader(self.__class__.__name__)
    self.handleEvent('onExitVehicle', player, vehicle)

  # handle ShowNeedRefillAmmoMessage
  def onShowNeedRefillAmmoMessage(self, showMessage):
    printHeader(self.__class__.__name__)
    self.handleEvent('onShowNeedRefillAmmoMessage', showMessage)

  # handle ShowWeaponOverHeatMessage
  def onShowWeaponOverHeatMessage(self, showMessage):
    printHeader(self.__class__.__name__)
    self.handleEvent('onShowWeaponOverHeatMessage', showMessage)

  def onPlayerHealed(self, attPlayer, occPlayer):
    self.handleEvent('onPlayerHealed', attPlayer, occPlayer)

  def onPlayerAmmoReplenished(self, attPlayer, recPlayer):
    self.handleEvent('onPlayerAmmoReplenished', attPlayer, recPlayer)

  def onPostFire(self, player):
    printHeader(self.__class__.__name__)
    self.handleEvent('onPostFire', player)

  def onCombatAreaLeftEntered(self, inside):
    printHeader(self.__class__.__name__)
    if not inside:
      self.missionTextManager.showLastMessage()
    self.handleEvent('onCombatAreaLeftEntered', inside)

# MoveArea_Mission
class MoveArea_Mission(Mission):
  def __init__(self, parent, pos, radius, squadOrder):
    Mission.__init__(self, parent)
    self.pos = pos
    self.radius = radius
    self.squadOrder = squadOrder

  def onStart(self):
    Mission.onStart(self)

    # create area trigger with specific position & radius
    self.triggerId = bf2.triggerManager.createPosTrigger(onMissionTrigger, self.pos, self.radius)

    # issue squad order to player
    if self.squadOrder != SONone:
      bf2.gameLogic.issueSquadOrder(g_team, 1, self.pos, self.squadOrder)

    self.targetEffect = self.missionTextManager.addTargetEffect(self.pos)

  def onStop(self):
    Mission.onStop(self)

    if self.targetEffect:
      self.missionTextManager.delTargetEffect(self.targetEffect)

  def onTrigger(self, triggerId, cp, vehicle, enter, userData):
    printHeader(self.__class__.__name__)
    if enter == True and self.triggerId == triggerId:
      bf2.triggerManager.destroy(self.triggerId)
      
      self.notifyResult(True)

# Round_Mission
class Round_Mission(Mission):
  def __init__(self, parent):
    Mission.__init__(self, parent)
    
    self.missionTextManager.initialize()
    
  def onStart(self):
    Mission.onStart(self)
    self.basic_mission = Basic_Mission(self)

    global g_StartSP
    if g_StartSP == "spname_pve_basic_16_5_medic_startpoint_1":
      mission = self.basic_mission

    mission.startMission()
    
  def onStop(self):
    Mission.onStop(self)
    host.sgl_setMissionCompleted( )

  def onPickupKit(self, player, item):
    printHeader(self.__class__.__name__)
    Mission.onPickupKit(self, player, item)
    
    if g_localPlayer.index != player.index:
      print("set time to live after death")
      item.kit_setParam('timeToLiveAfterDeath', 0.1)

    if g_localPlayer.index == player.index:
      self.missionTextManager.onPickupKit()

  def onDropKit(self, player, item):
    printHeader(self.__class__.__name__)
    Mission.onDropKit(self, player, item)
    
  def onPlayerSpawn(self, player, vehicle):
    Mission.onPlayerSpawn(self, player, vehicle)
    if player.index == g_localPlayer.index:
      self.missionTextManager.localPlayerSpawned()
     
  def onNoAmmo(self, player, object):
    Mission.onNoAmmo(self, player, object)
    global g_localPlayer
    if player.index == g_localPlayer.index:
      player.getVehicle().replenishAmmo(1000.0)
    
  def onVehicleDamage(self, attacker, object, damage):
    Mission.onVehicleDamage(self, attacker, object, damage)

    global g_localPlayer
    vehicle = g_localPlayer.getVehicle()
    if vehicle:
      if vehicle == object:
        self.missionTextManager.setHelp("tut_bas_sup_box")
      
  def onNotifyResult(self, subMission):
    Mission.onNotifyResult(self, subMission)
    if subMission.success:
      subMission.stopMission()

    if self.basic_mission.isSuccess():
      self.notifyResult(True)
      
  def onSuccessBonus(self):
    printHeader(self.__class__.__name__)
    Mission.onSuccessBonus(self)
    missionTime = (self.endPlayTime - self.startPlayTime)
    score = int(max(0, 60 - missionTime))
    host.mission_success_bonus(g_localPlayer.index, score)

  def onShowNeedRefillAmmoMessage(self, showMessage):
    printHeader(self.__class__.__name__)
    self.missionTextManager.onShowNeedRefillAmmoMessage(showMessage)

        # handle ShowWeaponOverHeatMessage
  def onShowWeaponOverHeatMessage(self, showMessage):
    printHeader(self.__class__.__name__)
    self.missionTextManager.onShowWeaponOverHeatMessage(showMessage)

# Basic_Mission
class Basic_Mission(Mission):
  def __init__(self, parent):
    Mission.__init__(self, parent)

  def onStart(self):
    Mission.onStart(self) 

    spawnObjectAtMissionPoint('wirefence_6m', 'mpname_pve_basic_16_hide_wirefence_6m_end', 'WeaponMissionFenceEnd')

    moveToheal     = MoveArea_Mission(self, GetSpawnPoint('spname_pve_basic_16_5_medic_0').getPosition(), 2, SOMove)
    moveToRevive   = MoveArea_Mission(self, GetMissionPoint('mpname_pve_basic_16_5_medic_middlepoint').getPosition(), 2, SOMove)
    moveToComplete = MoveArea_Mission(self, GetMissionPoint('mpname_pve_basic_16_5_medic_endpoint').getPosition(), 2, SOMove)

    healMission     = HealMission(self)
    reviveMission     = ReviveMission(self)

    moveToheal.combatArea = ['CombatArea_123_PvE_Basic_16_medic']

    def showMessage(msgs):
      def setMessage(self):
        for msg in msgs: 
          print msg
          self.missionTextManager.setHelp(*msg)
      return setMessage

    def spawnAndDestroyObjects(spawnList, destroyList):
      def ret(self):
        map(lambda _: spawnObjectAtMissionPoint(*_), spawnList)
        map(destroySpawnedObject, destroyList)
      return ret

    moveToheal.addEventHandler('onStart', showMessage([['hud_tut_med_0', '', 3, True], ['hud_tut_med_1']]))
    moveToRevive.addEventHandler('onStart', showMessage([['hud_tut_med_5']]))
    moveToComplete.addEventHandler('onStart', showMessage([['hud_tut_med_9']]))


    healMission.addEventHandler('onStart', showMessage([['hud_tut_AT_2']]))
    healMission.addEventHandler('onStart', showMessage([['hud_tut_med_2', '', 3, True], ['hud_tut_med_3', 'fe_gmo_tit_nbk_9']]))
    
    reviveMission.addEventHandler('onStart', showMessage([['hud_tut_med_6', '', 3, True], ['hud_tut_med_7', 'fe_gmo_tit_nbk_9']]))
    reviveMission.addEventHandler('onStop', lambda _: destroySpawnedObject('WeaponMissionFenceEnd'))
    
    missionList = [moveToheal, healMission, moveToRevive, reviveMission, moveToComplete]
    for x, y in zip(missionList[:-1], missionList[1:]):
      x.nextMission = y

    print("kitType : " + str(g_localPlayer.getKitType()))
    moveToheal.startMission()

  def onStop(self):
    Mission.onStop(self)
    
  def onPlayerSpawn(self, player, vehicle):
    Mission.onPlayerSpawn(self, player, vehicle)

  def onNotifyResult(self, subMission):
    Mission.onNotifyResult(self, subMission)
    if subMission.success:
      # stop sub-mission
      subMission.stopMission()
      newMission = subMission.nextMission

      # start new sub-mission
      if newMission != None:
        newMission.startMission()
      else:
        self.notifyResult(True)

# HealMission
class HealMission(Mission):
  def __init__(self, parent):
    Mission.__init__(self, parent)

  def onStart(self):
    Mission.onStart(self)
    self.groupID0 = 'spname_pve_basic_16_5_medic_0', 'spname_pve_basic_16_5_medic_1', 'spname_pve_basic_16_5_medic_3'
    self.groupID1 = 'spname_pve_basic_16_5_medic_02_1', 'spname_pve_basic_16_5_medic_02_2', 'spname_pve_basic_16_5_medic_02_3'
    self.groupID2 = 'spname_pve_basic_16_5_medic_03_0_1', 'spname_pve_basic_16_5_medic_03_0_2', 'spname_pve_basic_16_5_medic_03_0_3'

    ActiveSpawnPoint('cpname_pve_basic_16_5_medic_botpoint', True)
    self.spname = random.choice( self.groupID0 )
    self.botID = bf2.gameLogic.addBot(2, self.spname )
  
    self.botVehicle = None
    self.updateTimer = None
    self.lastHealTime = -1
    self.numOfHealedAIPlayer = 0
    
    spawnObjectAtMissionPoint('wirefence_6m', 'mpname_pve_basic_16_hide_wirefence_6m_start', 'WeaponMissionFence')
      
  def onStop(self):
    Mission.onStop(self)
    ActiveSpawnPoint('cpname_pve_basic_16_5_medic_botpoint', False)

    if self.updateTimer:
      self.updateTimer.destroy()
    if self.botVehicle:
      self.missionTextManager.delTargetEffect(self.botPos)
    bf2.triggerManager.destroy(self.botTriggerId)

  def onPlayerSpawn(self, player, vehicle):
    Mission.onPlayerSpawn(self, player, vehicle)
    if self.botID == player.index:
      self.botPos = self.missionTextManager.addTargetEffect(vehicle.getPosition())
      vehicle.setDamage(30)
      self.botVehicle = vehicle
      self.botTriggerId = bf2.triggerManager.createRadiusTrigger(vehicle, onMissionTrigger, '<<PCO>>', 3, (1, 2, 3))
      bf2.playerManager.addToSquad(g_team, 1, self.botID)
      bf2.gameLogic.enqueRadioMessage(self.botID, 'AIRMMedic',  'AIRCLocalMedic')
      bf2.gameLogic.issueSquadOrder(g_team, 1, GetSpawnPoint(self.spname).getPosition(), SOMove)

  def onSuccessBonus(self):
    printHeader(self.__class__.__name__)
    missionTime = (self.endPlayTime - self.startPlayTime)
    score = int(30 + max(0, 60 - missionTime))
    host.mission_success(g_localPlayer.index, score)
    print('  onSuccessBonus : ' + str(score))
        
  # handle onPlayerKilled
  def onPlayerKilled(self, victim, attacker, weapon, assists, object, activeItemIndex):
    Mission.onPlayerKilled(self, victim, attacker, weapon, assists, object, activeItemIndex)
    
    if self.botID == victim.index:
      if self.botVehicle:
        self.missionTextManager.delTargetEffect(self.botPos)
      bf2.triggerManager.destroy(self.botTriggerId)

  def onVehicleFullRepaired(self, object, attPlayer):
    printHeader(self.__class__.__name__)
    if self.botVehicle == object:
      self.numOfHealedAIPlayer += 1
      self.setMissionTextInfo()
      self.missionTextManager.delTargetEffect(self.botPos)
      bf2.playerManager.addToSquad(2, 2, self.botID)
      mp0 = GetMissionPoint('mpname_pve_basic_16_5_medic_botpoint').getPosition()
      mp1 = GetMissionPoint('mpname_pve_basic_16_5_medic_botpoint').getPosition()
      bf2.gameLogic.setWaypointsPatrol(self.botID, 1, mp0, mp1)

      if self.numOfHealedAIPlayer == 1:
        self.spname = random.choice( self.groupID1 )
        self.botID = bf2.gameLogic.addBot(2, self.spname )
        print('self.numOfHealedAIPlayer == 1 : ' + self.spname)
        for p in bf2.playerManager.getPlayers():
          if p.index == self.botID:
            self.botVehicle = p.getVehicle()
      if self.numOfHealedAIPlayer == 2:
        self.spname = random.choice( self.groupID2 )
        self.botID = bf2.gameLogic.addBot(2, self.spname )
        print('self.numOfHealedAIPlayer == 2 : ' + self.spname)
        for p in bf2.playerManager.getPlayers():
          if p.index == self.botID:
            self.botVehicle = p.getVehicle()
      if self.numOfHealedAIPlayer == 3:
        self.notifyResult(True)

  def setMissionTextInfo(self):
    if self.numOfHealedAIPlayer < 3:
      self.missionTextManager.setHelp('hud_tut_med_3', str(self.numOfHealedAIPlayer))
    else:
      self.missionTextManager.setHelp('hud_tut_med_4', '', 3)
      self.missionTextManager.setHelp('hud_tut_med_5')

  def onPlayerHealed(self, attPlayer, occPlayer):
    if attPlayer.index != occPlayer.index:
      self.lastHealTime = bf2.gameLogic.getPlayTime()
      if self.updateTimer == None:
        self.updateTimer = bf2.Timer(self.onUpdate, 1, 0)

  def onUpdate(self, data):
    now = bf2.gameLogic.getPlayTime()
    self.updateTimer.destroy()
    if self.lastHealTime != -1 and now - self.lastHealTime > 2:
      self.updateTimer = None
    else:
      self.updateTimer = bf2.Timer(self.onUpdate, 1, 0)


# ReviveMission
class ReviveMission(Mission):
  def __init__(self, parent):
    Mission.__init__(self, parent)

  def onStart(self):
    Mission.onStart(self)
    
    bf2.gameLogic.setRespawnTime(10)

    setPlayerKit(g_localPlayer, 'us_tut_medic_6')

    self.groupID0 = 'spname_pve_basic_16_5_medic_0', 'spname_pve_basic_16_5_medic_1', 'spname_pve_basic_16_5_medic_3'
    self.groupID1 = 'spname_pve_basic_16_5_medic_02_1', 'spname_pve_basic_16_5_medic_02_2', 'spname_pve_basic_16_5_medic_02_3'
    self.groupID2 = 'spname_pve_basic_16_5_medic_03_0_1', 'spname_pve_basic_16_5_medic_03_0_2', 'spname_pve_basic_16_5_medic_03_0_3'

    self.initAdd = 1;
    self.botVehicle = None
    self.botPos = None
    self.numRevivedAIPlayer = 0
    
    ActiveSpawnPoint('spname_pve_basic_16_5_medic_1', True)
    self.spname = random.choice( self.groupID2 )
    self.botID = bf2.gameLogic.addBot(2, self.spname )
    bf2.playerManager.addToSquad(g_team, 1, self.botID)

  def onStop(self):
    Mission.onStop(self)
    
    ActiveSpawnPoint('spname_pve_basic_16_5_medic_1', False)
    
    if self.botVehicle:
      self.missionTextManager.delTargetEffect(self.botPos)
      #self.botVehicle.removeChild('ambstat_tutoarrow')
    bf2.triggerManager.destroy(self.botTriggerId)
    
    if not self.isSuccess():
      self.removeBot()
    
  def onSuccessBonus(self):
    printHeader(self.__class__.__name__)
    missionTime = (self.endPlayTime - self.startPlayTime)
    score = int(30 + max(0, 60 - missionTime))
    host.mission_success(g_localPlayer.index, score)
    print('  onSuccessBonus : ' + str(score))

  def removeBot(self):
    bf2.gameLogic.removeBot(self.botID)
    
  def onPlayerSpawn(self, player, vehicle):
    Mission.onPlayerSpawn(self, player, vehicle)
    if self.botID == player.index:
      if self.botPos != None:
        self.missionTextManager.delTargetEffect(self.botPos)
      self.botPos = self.missionTextManager.addTargetEffect(vehicle.getPosition())
      vehicle.setDamage(0)
      self.botVehicle = vehicle
      self.botTriggerId = bf2.triggerManager.createRadiusTrigger(vehicle, onMissionTrigger, '<<PCO>>', 3, (1, 2, 3))
      bf2.playerManager.addToSquad(g_team, 1, self.botID)
      bf2.gameLogic.enqueRadioMessage(self.botID, 'AIRMMedic',  'AIRCLocalMedic')
      bf2.gameLogic.issueSquadOrder(g_team, 1, GetSpawnPoint(self.spname).getPosition(), SOMove)
      if( self.initAdd == 1):
        self.initAdd = 0
      else:
        self.setMissionTextInfo()
    else:
      bf2.gameLogic.setRespawnTime(10)
      
  def setMissionTextInfo(self):
    if self.numRevivedAIPlayer < 3:
      self.missionTextManager.setHelp('hud_tut_med_7', str(self.numRevivedAIPlayer))
    else:
      self.missionTextManager.setHelp('hud_tut_med_7')


  # handle onPlayerDeath
  def onPlayerDeath(self, victim):
    printHeader(self.__class__.__name__)

    if self.botID == victim.index:
      bf2.triggerManager.destroy(self.botTriggerId)

  def onPlayerKilled(self, victim, attacker, weapon, assists, object, activeItemIndex):
    if victim != None and attacker != None and victim.index == attacker.index:
      bf2.gameLogic.setRespawnTime(0)

  # handle onPlayerRevived
  def onPlayerRevived(self, victim, attacker):
    printHeader(self.__class__.__name__)
    if victim.isAIPlayer() and self.botID == victim.index:
      self.numRevivedAIPlayer += 1
      self.setMissionTextInfo()
      bf2.playerManager.addToSquad(2, 2, self.botID)
      self.missionTextManager.delTargetEffect(self.botPos)
      mp0 = GetMissionPoint('mpname_pve_basic_16_5_medic_botpoint').getPosition()
      mp1 = GetMissionPoint('mpname_pve_basic_16_5_medic_botpoint').getPosition()
      bf2.gameLogic.setWaypointsPatrol(self.botID, 1, mp0, mp1)
      if self.numRevivedAIPlayer == 1:
        self.spname = random.choice( self.groupID1 )
        self.botID = bf2.gameLogic.addBot(2, self.spname )
        self.initAdd = 1;
      if self.numRevivedAIPlayer == 2:
        self.spname = random.choice( self.groupID0 )
        self.botID = bf2.gameLogic.addBot(2, self.spname )
        self.initAdd = 1;
      if self.numRevivedAIPlayer == 3:
        self.notifyResult(True)


# handle onMissionPickupKit
def onMissionPickupKit(player, item):
  setIndentHeader()
  printIndent("onMissionPickupKit " + item.templateName)
  for activeMission in activeMissions:
    activeMission.onPickupKit(player, item)

# handle onMissionDropKit
def onMissionDropKit(player, item):
  setIndentHeader()
  printIndent("onMissionDropKit " + item.templateName)
  for activeMission in activeMissions:
    activeMission.onDropKit(player, item)

# handle onMissionVehicleSpawned
def onMissionVehicleSpawned(vehicle, spawner):
  setIndentHeader()
  printIndent("onMissionVehicleSpawned")
  for activeMission in activeMissions:
    activeMission.onVehicleSpawned(vehicle, spawner)
    
# handle onMissionNoAmmo
def onMissionNoAmmo(player, object):
  setIndentHeader()
  printIndent("onMissionNoAmmo")
  for activeMission in activeMissions:
    activeMission.onNoAmmo(player, object)

# handle onMissionVehicleDamage
def onMissionVehicleDamage(attacker, object, damage):
  setIndentHeader()
  printIndent("onMissionVehicleDamage")
  for activeMission in activeMissions:
    activeMission.onVehicleDamage(attacker, object, damage)

# handle onMissionVehicleDestroyed
def onMissionVehicleDestroyed(object, attacker):
  setIndentHeader()
  printIndent("onMissionVehicleDestroyed")
  for activeMission in activeMissions:
    activeMission.onVehicleDestroyed(object, attacker)
  
# handle onMissionVehicleFullRepaired
def onMissionVehicleFullRepaired(object, attPlayer):
  setIndentHeader()
  printIndent("onMissionVehicleFullRepaired")
  for activeMission in activeMissions:
    activeMission.onVehicleFullRepaired(object, attPlayer)

# handle onMissionTrigger
def onMissionTrigger(triggerId, cp, vehicle, enter, userData):
  setIndentHeader()
  printIndent("onMissionTrigger")
  for activeMission in activeMissions:
    activeMission.onTrigger(triggerId, cp, vehicle, enter, userData)

# handle onMissionPlayerDeath
def onMissionPlayerDeath(victim):
  setIndentHeader()
  printIndent("onMissionPlayerDeath")
  for activeMission in activeMissions:
    activeMission.onPlayerDeath(victim)

# handle onMissionPlayerKilled
def onMissionPlayerKilled(victim, attacker, weapon, assists, object, activeItemIndex):
  setIndentHeader()
  printIndent("onMissionPlayerKilled")
  for activeMission in activeMissions:
    activeMission.onPlayerKilled(victim, attacker, weapon, assists, object, activeItemIndex)

# handle onMissionPlayerHealPoint
def onMissionPlayerHealPoint(player, object):
  setIndentHeader()
  printIndent("onMissionPlayerHealPoint")
  for activeMission in activeMissions:
    activeMission.onPlayerHealPoint(player, object)
    
# handle onMissionPlayerGiveAmmoPoint
def onMissionPlayerGiveAmmoPoint(player, object):
  setIndentHeader()
  printIndent("onMissionPlayerHealPoint")
  for activeMission in activeMissions:
    activeMission.onPlayerGiveAmmoPoint(player, object)

# handle onMissionPlayerGiveAmmoPoint
def onMissionPlayerAmmoRefilled(player, object):
  setIndentHeader()
  printIndent("onMissionPlayerAmmoRefilled")
  for activeMission in activeMissions:
    activeMission.onPlayerAmmoRefilled(player, object)

# handle onMissionShowNeedRefillAmmoMessage
def onMissionShowNeedRefillAmmoMessage(showMessage):
  for activeMission in activeMissions:
    activeMission.onShowNeedRefillAmmoMessage(showMessage)

# handle onMissionShowWeaponOverHeatMessage
def onMissionShowWeaponOverHeatMessage(showMessage):
  for activeMission in activeMissions:
    activeMission.onShowWeaponOverHeatMessage(showMessage)

# handle onMissionPlayerHealed
def onMissionPlayerHealed(attPlayer, occPlayer):
  for activeMission in activeMissions:
    activeMission.onPlayerHealed(attPlayer, occPlayer)

# handle onMissionPlayerAmmoReplenished
def onMissionPlayerAmmoReplenished(attPlayer, recPlayer):
  for activeMission in activeMissions:
    activeMission.onPlayerAmmoReplenished(attPlayer, recPlayer)

def onMissionPostFire(player):
  map(lambda _: _.onPostFire(player), activeMissions)

def onMissionCombatAreaLeftEntered(inside):
  map(lambda _: _.onCombatAreaLeftEntered(inside), activeMissions)

# handle onMissionPlayerRevived
def onMissionPlayerRevived(victim, attacker):
  setIndentHeader()
  printIndent("onMissionPlayerRevived")
  for activeMission in activeMissions:
    activeMission.onPlayerRevived(victim, attacker)

# handle onMissionCPStatusChange
def onMissionCPStatusChange(cp, top):
  setIndentHeader()
  printIndent("onMissionCPStatusChange")
  for activeMission in activeMissions:
    activeMission.onCPStatusChange(cp, top)

# handle onMissionPlayerSpawn
def onMissionPlayerSpawn(player, vehicle):
  setIndentHeader()
  printIndent("onMissionPlayerSpawn")
  for activeMission in activeMissions:
    activeMission.onPlayerSpawn(player, vehicle)

# handle onMissionEnterVehicle
def onMissionEnterVehicle(player, vehicle):
  setIndentHeader()
  printIndent("onMissionEnterVehicle")
  for activeMission in activeMissions:
    activeMission.onEnterVehicle(player, vehicle)

# handle onMissionExitVehicle
def onMissionExitVehicle(player, vehicle):
  setIndentHeader()
  printIndent("onMissionExitVehicle")
  for activeMission in activeMissions:
    activeMission.onExitVehicle(player, vehicle)

# ActiveSpawnPoint
def ActiveSpawnPoint(spawnPointName, active):
  spawnPointName = spawnPointName.lower()
  global g_allSpawnPoints
  if g_allSpawnPoints.has_key(spawnPointName):
      g_allSpawnPoints[spawnPointName].spawnPoint_setParam('active', active)
      return g_allSpawnPoints[spawnPointName]
  return None

def ActiveObjectSpawner(objectSpawnerName, active):
  objectSpawnerName = objectSpawnerName.lower()
  if g_allObjectSpawners.has_key(objectSpawnerName):
    g_allObjectSpawners[objectSpawnerName].spawner_setParam('active', active)
    return g_allObjectSpawners[objectSpawnerName]
  return None

# GetObjectSpawner
def GetObjectSpawner(objectSpawnerName):
  objectSpawnerName = objectSpawnerName.lower()
  if g_allObjectSpawners.has_key(objectSpawnerName):
    return g_allObjectSpawners[objectSpawnerName]
  return None

def GetObjectSpawnerPosition(objectSpawnerName):
  spawner = GetObjectSpawner(objectSpawnerName)
  return spawner.getPosition()
        
# GetControlPointPosition
def GetControlPoint(controlPointName):
  global g_controlPoints
  for controlPoint in g_controlPoints:
    if controlPoint.getName() == controlPointName:
      return controlPoint
  print("no control point : " + controlPointName)
  return None

# GetControlPointPosition
def GetControlPointPosition(controlPointName):
  global g_controlPoints
  for controlPoint in g_controlPoints:
    if controlPoint.getName() == controlPointName:
      return controlPoint.getPosition()
  print("no control point position : " + controlPointName)
  return None

# GetSpawnPoint
def GetSpawnPoint(spawnPointName):
  spawnPointName = spawnPointName.lower()
  global g_allSpawnPoints
  if g_allSpawnPoints.has_key(spawnPointName):
    return g_allSpawnPoints[spawnPointName]
  print("no spawn point position : " + spawnPointName)
  return None

# GetMissionPoint
def GetMissionPoint(missionPointName):
  missionPointName = missionPointName.lower()
  global g_allMissionPoints
  if g_allMissionPoints.has_key(missionPointName):
      return g_allMissionPoints[missionPointName]
  print("no mission point position : " + missionPointName)      
  return None
