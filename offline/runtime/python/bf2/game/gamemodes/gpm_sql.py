import host
import bf2
import math

from bf2 import g_debug

# Kit Type
KTE_ASSAULT = 0
KTE_MEDIC = 1
KTE_ENGINEER = 2
KTE_AT = 3
KTE_SNIPER = 4
KTE_SPECOPS = 5
KTE_SUPPORT = 6

# TEAM
TEAM_RUS = 1
TEAM_USA = 2

def init():
  if g_debug: print "gpm_sql init()"
  host.registerGameStatusHandler(onGameStatusChanged)
  if host.sgl_getIsAIGame() == 1:
    host.sh_setEnableCommander(1)
  else:
    host.sh_setEnableCommander(1)
  
  host.registerHandler('TimeLimitReached', onTimeLimitReached, 1)
  host.registerHandler('NoPlayersInTeam', onNoPlayersInTeam, 1)
 
  print "gpm_sql.py initialized"

def deinit():
  if g_debug: print "gpm_sql deinit()"
  bf2.triggerManager.destroyAllTriggers()

  host.unregisterGameStatusHandler(onGameStatusChanged)

  host.unregisterHandler('PlayerSpawn', onPlayerSpawn)
  host.unregisterHandler('PickupKit', onPickupKit)
  host.unregisterHandler('TimeLimitReached', onTimeLimitReached)
  host.unregisterHandler('NoPlayersInTeam', onNoPlayersInTeam)
  host.unregisterHandler('TicketLimitReached', onTicketLimitReached)

  print "gpm_sql.py uninitialized"

def onGameStatusChanged(status):
  if status == bf2.GameStatus.Playing:
    host.registerHandler('PlayerSpawn', onPlayerSpawn)
    host.registerHandler('PickupKit', onPickupKit)

    ticketsTeam1 = calcStartTickets(bf2.gameLogic.getDefaultTickets(1))
    ticketsTeam2 = calcStartTickets(bf2.gameLogic.getDefaultTickets(2))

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

    host.registerHandler('TicketLimitReached', onTicketLimitReached)

    print 'init end.'


def onPlayerSpawn(player, vehicle):
  if player == None:
    return
  kitType = player.getKitType()
  if type(kitType) in (type(()), type([])):
    kitType = len(kitType) > 0 and kitType[0] or -1
  if player.isAIPlayer() and kitType == KTE_MEDIC:
    kitname = 'us_medic_sql'
    if player.getTeam() == TEAM_RUS:
      kitname = 'mec_medic_sql'
    kitObj = bf2.objectManager.spawnObject(kitname, (0.0,0.0,0.0))
    if kitObj != None:
      player.setKit(kitObj)

def onPickupKit(player, item):
  if player != None and item != None and player.isAIPlayer():
    item.kit_setParam('timeToLiveAfterDeath', 0.04)

def calcStartTickets(mapDefaultTickets):
  return int(mapDefaultTickets * (bf2.serverSettings.getTicketRatio() / 100.0))

def onTimeLimitReached(value):
  team1tickets = bf2.gameLogic.getTickets(1)
  team2tickets = bf2.gameLogic.getTickets(2)

  winner = 0
  victoryType = bf2.VictoryType.DRAW
  if team1tickets > team2tickets:
    winner = 1
    victoryType = bf2.VictoryType.WIN_TIMELIMIT_REACHED
  elif team1tickets < team2tickets:
    winner = 2
    victoryType = bf2.VictoryType.WIN_TIMELIMIT_REACHED

  host.sgl_endGame(winner, victoryType, 0)

def onNoPlayersInTeam(team):
  winner = (2 - team) + 1
  victoryType = bf2.VictoryType.WIN_WITHDRAW
  host.sgl_endGame(winner, victoryType, 0)

def onTicketLimitReached(team, limitId):
  if limitId == -1:
    winner = 0
    if team == 1:
      winner = 2
    elif team == 2:
      winner = 1
    bf2.gameLogic.setTicketState(1, 0)
    bf2.gameLogic.setTicketState(2, 0)
    host.sgl_endGame(winner, bf2.VictoryType.WIN_TICKETLIMIT_REACHED, 0)
  else:
    updateTicketWarning(team, limitId)

def updateTicketWarning(team, limitId):
  oldTicketState = bf2.gameLogic.getTicketState(team)
  newTicketState = 0

  if oldTicketState >= 20:
    newTicketState = 20

  if limitId == -2:
    newTicketState = 20
  elif limitId == 2:
    newTicketState = 0
  elif limitId == -3:
    newTicketState += 1
  elif limitId == -4:
    newTicketState += 2
  elif limitId == -5:
    newTicketState += 3
  elif limitId == -6:
    newTicketState += 4
  elif limitId == -7:
    newTicketState += 5
  elif limitId == -8:
    newTicketState += 6

  if oldTicketState != newTicketState:
    bf2.gameLogic.setTicketState(team, newTicketState)
