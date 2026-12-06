# airborne

import host
import bf2
import math

from bf2 import g_debug


def init():
	if g_debug: print "gpm_ab.py initializing..."
	#initScoringConquest()

	# events hook
	host.registerGameStatusHandler(onGameStatusChanged)
	if host.sgl_getIsAIGame() == 1:
		host.sh_setEnableCommander(1)
	else:
		host.sh_setEnableCommander(1)
		
	host.registerHandler('TimeLimitReached', onTimeLimitReached, 1)	
	host.registerHandler('NoPlayersInTeam', onNoPlayersInTeam, 1)

	print "gpm_ab.py initialized"


def deinit():
	bf2.triggerManager.destroyAllTriggers()
	
	host.unregisterGameStatusHandler(onGameStatusChanged)
	
	host.unregisterHandler('NoPlayersInTeam', onNoPlayersInTeam)
	host.unregisterHandler('TimeLimitReached', onTimeLimitReached)	

	print "gpm_ab.py uninitialized"



def onGameStatusChanged(status):

	if status == bf2.GameStatus.Playing: 

		host.console_run( "gameLogic.setUseTicketRule 0" )

		if g_debug: print "Airborne gamemode initialized."

	elif status == bf2.GameStatus.Ending:
		host.console_run( "gameLogic.setUseTicketRule 1" )
	else:
		bf2.triggerManager.destroyAllTriggers()

	

def onTimeLimitReached(value):
	team1tickets = bf2.gameLogic.getTickets(1)
	team2tickets = bf2.gameLogic.getTickets(2)

	winner = 0
	victoryType = bf2.VictoryType.DRAW
	if team1tickets > team2tickets:
		winner = 1
		victoryType = bf2.VictoryType.WIN_TIMELIMIT_REACHED
	elif team2tickets > team1tickets:
		winner = 2
		victoryType = bf2.VictoryType.WIN_TIMELIMIT_REACHED

	host.sgl_endGame(winner, victoryType, 0)

def onNoPlayersInTeam(team):
	winner = (2 - team) + 1
	victoryType = bf2.VictoryType.WIN_WITHDRAW
	host.sgl_endGame(winner, victoryType, 0)

