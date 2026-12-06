import host
import bf2

from bf2 import g_debug

g_combatAreas = [ 'CombatArea_0_Default', 'CombatArea_48_mnt_01', 'CombatArea_18_mnt_02', 'CombatArea_75_mnt_03' ]

def init():
	print "gpm_nmt.py initializing..."
	print "=================================="
	print "============= ver 1.0 ==============="
	print "=================================="
	
	host.registerGameStatusHandler(onGameStatusChanged)
	
	print "gpm_nmt.py initialized"


def deinit():
	print "gpm_nmt.py uninitializing"
	bf2.triggerManager.destroyAllTriggers()
	host.unregisterGameStatusHandler(onGameStatusChanged)
	
	print "gpm_nmt.py uninitialized"

def onGameStatusChanged(status):
	print "onGameStatusChanged - ", status
	if status == bf2.GameStatus.Playing:
		print "Playing"
		#mis = Mission(None)
		#mis.startMission()
"""
class Mission(object):
	def __init__(self, parent):
		self.parent = parent
		
	def startMission(self):
		self.onStart()
		
	def ChangeCombatArea(self, prevArea, nextArea):
		print "========================="
		print "=== Mission ChangeCombatArea ==="
		print "=== prevArea : ",  prevArea
		print "=== nextArea : ",  nextArea
		print "========================="
		bf2.gameLogic.setWorkingCombatArea(g_combatAreas[prevArea], False)
		bf2.gameLogic.setWorkingCombatArea(g_combatAreas[nextArea], True)
		
	def onStart(self):
		print "=================="
		print "=== Mission onStart ==="
		print "=================="
		bf2.gameLogic.setWorkingCombatArea(g_combatAreas[0], False)
		bf2.gameLogic.setWorkingCombatArea(g_combatAreas[1], True)
		bf2.gameLogic.setWorkingCombatArea(g_combatAreas[2], False)
		bf2.gameLogic.setWorkingCombatArea(g_combatAreas[3], False)
		
		self.stageChangeTimer = bf2.Timer(self.onStageChage, 30, 0, None)
	
	def onStageChage(self, data):
		print "============================="
		print "=== Mission onStageChage ==="
		print "============================="
		self.stageChangeTimer.destroy()
		self.ChangeCombatArea(1, 2)
"""