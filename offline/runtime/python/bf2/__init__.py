import host
import sys

from bf2.Timer import Timer

class GameStatus:
	Playing = 1
	EndGame = 2
	PreGame = 3
	Paused = 4
	RestartServer = 5
	NotConnected = 6
	StartCountDown = 9
	Ending = 10

class VictoryType:
	# common
	DRAW = 0
	WIN_WITHDRAW = 1

	# conquest, team death match
	WIN_TICKETLIMIT_REACHED = 3
	WIN_TIMELIMIT_REACHED = 3
	
	# pve
	FINISH_PVE = 3

	# escort
	DEFEND_WIN_TIMELIMIT = 3
	ATTACK_WIN_ALLCP_CAPTURED = 4
	WIN_TANKDISTANCE = 5
	

weapon_category_none = 0
weapon_category_assault = 1
weapon_category_assaultgrn = 2
weapon_category_carbine = 3
weapon_category_lmg = 4
weapon_category_sniper = 5
weapon_category_pistol = 6
weapon_category_ataa = 7
weapon_category_smg = 8
weapon_category_shotgun = 9
weapon_category_knife = 10
weapon_category_c4 = 11
weapon_category_claymore = 12
weapon_category_handgrenade = 13
weapon_category_shockpad = 14
weapon_category_atmine = 15
weapon_category_targeting = 16
weapon_category_support = 17
weapon_category_station = 18
weapon_category_artillery = 19
weapon_category_auto_cannon = 20
weapon_category_bomb = 21
weapon_category_cannon_tnk = 22
weapon_category_flare = 23
weapon_category_machinegun = 24
weapon_category_missile_aam = 25
weapon_category_missile_agm = 26
weapon_category_missile_antitank = 27
weapon_category_missile_sam = 28
weapon_category_rocket = 29
weapon_category_smoke = 30
weapon_category_max = 31


playerManager = None
objectManager = None
triggerManager = None
gameLogic = None
serverSettings = None
gameServer = None

g_debug = 0
g_scoreDebug = 0
g_scoreLog = 1


# set up singletons
import bf2.PlayerManager
import bf2.ObjectManager
import bf2.TriggerManager
import bf2.GameLogic
playerManager = bf2.PlayerManager.PlayerManager()
objectManager = bf2.ObjectManager.ObjectManager()
triggerManager = bf2.TriggerManager.TriggerManager()
gameLogic = bf2.GameLogic.GameLogic()
serverSettings = bf2.GameLogic.ServerSettings()
gameServer = bf2.GameLogic.GameServer()

# these are for wrapping purposes when converting c++ pointers into python objects
playerConvFunc = playerManager.getPlayerByIndex

class fake_stream:
	"""Implements stdout and stderr on top of BF2's log"""
	def __init__(self, name):
		self.name = name
		self.buf = ''

	def write(self, str):
		if len(str) == 0: return
		self.buf += str
		if str[-1] == '\n':
			host.log(self.name + ': ' + self.buf[0:-1])
			self.buf = ''

	def flush(self): pass
	def close(self): pass

class fake_stream2:
	"""Implements stdout and stderr on top of BF2's log"""
	def __init__(self, name):
		self.buf = [str(name), ': '] 

	def write(self, str):
		if len(str) == 0: return
		if str[-1] != '\n':
			self.buf.append (str)
		else:
			self.buf.append (str[0:-1])
			host.log("".join (self.buf))
			self.buf = [] 

	def flush(self): pass
	def close(self): pass

def init_module():
	import bf2.offline_bots
	bf2.offline_bots.init()
	# set up stdout and stderr to map to the host's logging function
	sys.stdout = fake_stream('stdout')
	sys.stderr = fake_stream('stderr')

#	import game.scoringCommon
#	game.scoringCommon.init()

	#try:
	#	import bf2.stats.fragalyzer_log
	#except ImportError:
	#	print "Fragalyzer log module not found."
	#else:
	#	bf2.stats.fragalyzer_log.init()
	
	try:
		import bf2.stats.stats
	except ImportError:
		print "Official stats module not found."
	else:
		bf2.stats.stats.init()

	try:
		import bf2.stats.endofround
	except ImportError:
		print "Endofround module not found."
	else:
		bf2.stats.endofround.init()


	if not gameLogic.isAIGame():
	
		try:
			import bf2.stats.snapshot
		except ImportError:
			print "Snapshot module not found."
		else:
			bf2.stats.snapshot.init()
		
		try:
			import bf2.stats.medals
		except ImportError:
			print "Medal awarding module not found."
		else:
			bf2.stats.medals.init()
	
		try:
			import bf2.stats.rank
		except ImportError:
			print "Rank awarding module not found."
		else:
			bf2.stats.rank.init()
		
	try:
		import bf2.stats.unlocks
	except ImportError:
		print "Unlock awarding module not found."
	else:
		bf2.stats.unlocks.init()
			
#	try:
#		import bf2.stats.test
#	except ImportError:
#		print "test module not found."
#	else:
#		bf2.stats.test.init()
