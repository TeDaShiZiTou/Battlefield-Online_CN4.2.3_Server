# medals upgrades

import host
import bf2.PlayerManager
import bf2.Timer
from bf2.stats.constants import *
from bf2.stats.medal_data import *
from bf2 import g_debug
from bf2.stats.stats import getStatsMap, getPlayerConnectionOrderIterator, setPlayerConnectionOrderIterator


sessionPlayerRankupCalls = {}
def resetSessionRankupCalls():
	sessionPlayerRankupCalls = {}

sessionPlayerMedalMap = {}
def getMedalMap():
	global sessionPlayerMedalMap
	return sessionPlayerMedalMap

def setMedalMap(map):
	global sessionPlayerMedalMap
	sessionPlayerMedalMap = map

g_lastPlayerChecked = 0



def init():
	# Events
	#if not host.ss_getParam('ranked'): return
	if g_debug: print "Medal awarding module initialize"
	return
	
	host.registerHandler('PlayerConnect', onPlayerConnect, 1)
	host.registerHandler('PlayerDisconnect', onPlayerDisconnect, 1)
	host.registerHandler('PlayerStatsResponse', onStatsResponse, 1)
	host.registerHandler('PlayerAwardsResponse', onAwardsResponse, 1)
	host.registerHandler('PlayerSetRankResponse', onSetRankResponse, 1)
	host.registerHandler('PlayerDisconnectResponse', onDisconnectResponse, 1)
	host.registerHandler('PlayerGrantAwardResponse', onGrantAwardResponse, 1)
	host.registerHandler('RemoteSettings', onRemoteSettings, 1)
	host.registerGameStatusHandler(onGameStatusChanged)

	if g_debug: print "Medal awarding module initialized"



updateTimer = None

def onGameStatusChanged(status):
	global updateTimer
	if status == bf2.GameStatus.Playing:
		host.registerHandler('PlayerKilled', onPlayerKilled3)
		#host.registerHandler('PlayerDeath', onPlayerDeath)
		#host.registerHandler('ExitVehicle', onExitVehicle)
		host.registerHandler('PlayerScore', onPlayerScore)

		if updateTimer:
			updateTimer.destroy()
	
		updateTimer = bf2.Timer(onUpdate, 1, 0)
		updateTimer.setRecurring(1)
	
		# connect already connected players if reinitializing
		for p in bf2.playerManager.getPlayers():
			onPlayerConnect(p)
			
		global g_lastPlayerChecked
		g_lastPlayerChecked = 0
	
	
	elif status == bf2.GameStatus.EndGame:
		host.unregisterHandler('PlayerKilled', onPlayerKilled3)
		#host.unregisterHandler('PlayerDeath', onPlayerDeath)
		#host.unregisterHandler('ExitVehicle', onExitVehicle)
		host.unregisterHandler('PlayerScore', onPlayerScore)
	
		givePositionalMedals(True, bf2.gameLogic.getWinner())
				
		pids = []
		for p in bf2.playerManager.getPlayers():
			p.stats.roundRankup = 0
			bf2.stats.snapshot.accPlayerGlobalStats(p)
			pids.append( str(p.getProfileId()) )
		
		# produce snapshot
		bf2.stats.snapshot.invoke()
		
		if len(pids) > 0:
			args = "&mode=players&sPid="
			args += ",".join(pids)
			if g_debug: print "Requesting updated stats: " + args
			success = host.pers_plrRequestStats(int(pids[0]), 1, args, 0)
			
		if g_debug: print "Destroyed timer"
		if updateTimer:
			updateTimer.destroy()



def onRemoteSettings(success):
	if success:
		bf2.stats.medal_data.update_rank_criteria()


def onGrantAwardResponse(success, profileId, data, awardId, awardLevel):
	if g_debug: print "onGrantAwardResponse, success: " + str(success)


def onPlayerConnect(player):
	id = player.stats.connectionOrderNr
	reconnect = id in sessionPlayerMedalMap
	
	if not reconnect:
		newMedalSet = MedalSet()
		sessionPlayerMedalMap[id] = newMedalSet

	player.medals = sessionPlayerMedalMap[id]
	player.medals.connect(reconnect)

	if not reconnect:	
		#rank
		player.score.rank = 0

		if g_debug: print "Added player %d to medal checking" % (player.index)
	else:
		player.score.rank = player.stats.rank
		
		if g_debug: print "Readded player %d to medal checking" % (player.index)


#	if player.getProfileId() > 2000:
#		if host.ss_getParam('ranked'):
#			if not reconnect:
#				# get persistant stats from gamespy
#				success = host.pers_plrRequestStats(player.index, 1, "&mode=base", 0)
#				success = host.pers_plrRequestAwards(player.index, 1, "")
#				success = host.pers_plrRequestUnlocks(player.index, 1)
#			else:
#				success = host.pers_plrRequestStats(player.index, 1, "&mode=base", 1)
#				success = host.pers_plrRequestUnlocks(player.index, 1)
			
	
	
	
def onPlayerDisconnect(player):
	totalScore = int(player.score.score - player.score.diffRankScore)
	if 'gsco' in player.medals.globalKeys:
		totalScore += int(player.medals.globalKeys['gsco'])

	totalExp = int(player.score.experienceScore)
	if 'expts' in player.medals.globalKeys:
		totalExp += int(player.medals.globalKeys['expts'])

	totalAwbPoints = int(player.score.awayBonusScore)
	if 'bnspt' in player.medals.globalKeys:
		totalAwbPoints += int(player.medals.globalKeys['bnspt'])

	if host.pers_plrDisconnect( player.getProfileId(), player.score.score, totalScore, int(player.score.experienceScore), totalExp, int(player.score.awayBonusScore), totalAwbPoints ):
		if g_debug: print "pers_plrDisconnect() called successfully for player: ", player.getName()

		
def onDisconnectResponse(succeeded, profileId, data, roundScore, roundExp, roundAwb):
	if succeeded:
		playerStats = None
		for stats in getStatsMap().itervalues():
			if profileId == stats.profileId:
				playerStats = stats
				break

		if playerStats == None:
			print "No player stats found for profileId: " + str(profileId)
			return

		if g_debug:
			print "Using medals from conn nr: " + str( playerStats.connectionOrderNr )
		medals = sessionPlayerMedalMap[ playerStats.connectionOrderNr ]
		
		if 'expts' in medals.globalKeys:
			medals.globalKeys['expts'] += roundExp
		else:
			if g_debug: 
				print "'expts' not found in globalKeys!"

		if 'bnspt' in medals.globalKeys:
			medals.globalKeys['bnspt'] += roundAwb

		if 'crpt' in medals.globalKeys:
			medals.globalKeys['crpt'] += (roundScore - playerStats.localScore.diffRankScore) + roundExp + roundAwb
		
		if 'gsco' in medals.globalKeys:
			medals.globalKeys['gsco'] += roundScore - playerStats.localScore.diffRankScore

		#Reset current scores to prevent player recieving to much score
		playerStats.localScore.diffRankScore = roundScore
		
		playerStats.localScore.experienceScoreIAR += roundExp
		playerStats.localScore.awayBonusScoreIAR += roundAwb
		
		playerStats.localScore.experienceScore = playerStats.localScore.experienceScore - roundExp
		playerStats.localScore.awayBonusScore = playerStats.localScore.awayBonusScore - roundAwb		

class MedalSet:
	def __init__(self):
		self.gsiMedals = {}
		self.roundMedals = {}
		self.globalKeys = {}
		
		
	def connect(self, reconnect):

		if not reconnect:		
			if g_debug: print "getting medals from gamespy"
		
			# init position medals
			self.placeMedals = [0, 0, 0]
		
		else:
			# already connected, just clear round-only medals

			if g_debug: print "just resetting unkept medals"
			for medal in medal_data:
				id = medal[0]
				
				# LIMIT_SINGLE medals can only be gotten once in career, so don't clear these for the next round
				if medal[2] == LIMIT_MULTI and id in self.roundMedals:
					del self.roundMedals[id]			
	
		self.placeMedalThisRound = 0		
				
		if g_debug: print "roundmedals: ", self.roundMedals
		
	
	def getSnapShot(self):
		medalKeys = {}
		prevKeys = {}
		
		# sum up medals with same key into one record (badges), for backend state and for current game state
		for medal in medal_data:
			id = medal[0]
			key = medal[0] #Not separate values anymore
			
			if '_' in medal[0]:
				
				# do special level calculation on badges, as they are sent as one key, but received as several
				if id in self.roundMedals:
					if not key in medalKeys:
						# can only have one
						medalKeys[key] = 1
					else:
						# increase medal level
						medalKeys[key] = medalKeys[key] + 1
	
				if id in self.gsiMedals:
					if not key in prevKeys:
						# can only have one
						prevKeys[key] = 1
					else:
						# increase medal level
						prevKeys[key] = prevKeys[key] + 1
		
		
			else:
			
				# regular medals
				if id in self.roundMedals:
					medalKeys[key] = self.roundMedals[id]
				
				if id in self.gsiMedals:
					prevKeys[key] = self.gsiMedals[id]


		# only send medal stats when we have increased level
		removeList = []
		for key in medalKeys:
			if key in prevKeys:
				if prevKeys[key] >= medalKeys[key]:

					# already had this medal, no need to send in snapshot
					removeList += [key]
		
		for key in removeList:
			del medalKeys[key]
		
		if self.placeMedalThisRound == 1:
			medalKeys['202'] = 1
		elif self.placeMedalThisRound == 2:
			medalKeys['201'] = 1
		elif self.placeMedalThisRound == 3:
			medalKeys['200'] = 1
			
		
		keyvals = []
		for k in medalKeys:
			keyvals.append ("\\".join((("awe" + k), str(medalKeys[k]))))
				
		return "\\".join(keyvals)



def givePositionalMedals(endOfRound, winningTeam):
	if endOfRound:
	
		# give medals for position
		sortedPlayers = []
		
		statsMap = getStatsMap()
		for sp in statsMap.itervalues():
			if sp.score > 0:
				sortedPlayers += [((sp.score, sp.skillScore, -sp.deaths), sp.connectionOrderNr)]

		sortedPlayers.sort()
		sortedPlayers.reverse()
		
		global sessionPlayerMedalMap
		if len(sortedPlayers) > 0 and sortedPlayers[0][1] in sessionPlayerMedalMap:
			sessionPlayerMedalMap[sortedPlayers[0][1]].placeMedals[0] += 1
			sessionPlayerMedalMap[sortedPlayers[0][1]].placeMedalThisRound = 1
		if len(sortedPlayers) > 1 and sortedPlayers[1][1] in sessionPlayerMedalMap:
			sessionPlayerMedalMap[sortedPlayers[1][1]].placeMedals[1] += 1
			sessionPlayerMedalMap[sortedPlayers[1][1]].placeMedalThisRound = 2
		if len(sortedPlayers) > 2 and sortedPlayers[2][1] in sessionPlayerMedalMap:
			sessionPlayerMedalMap[sortedPlayers[2][1]].placeMedals[2] += 1
			sessionPlayerMedalMap[sortedPlayers[2][1]].placeMedalThisRound = 3
			
				

def onUpdate(data):
	global g_lastPlayerChecked	

	#check one player
	for i in range (0, 2):
		p = bf2.playerManager.getNextPlayer(g_lastPlayerChecked)
		if not p: break
			
		if p.isAlive() and not p.isAIPlayer():
			checkMedals(p)
		
		g_lastPlayerChecked = p.index
		
	
def onPlayerKilled3(victim, attacker, weapon, assists, object, activeItemIndex):
	if attacker != None:
		checkMedals(attacker)

def onPlayerDeath(victim, vehicle):
	#For killstreak pins etc.
	checkMedals(victim)
		
def onExitVehicle(player, vehicle):
	checkMedals(player)


def onPlayerScore(player, difference):
	if player != None and difference > 0:
		checkRank(player)


def checkMedals(player):
	if player == None or not player.isValid():
		return

	if not player.isAlive():
		return 
		
	if g_debug:
		print "checking medals player %d" % player.index
		print "  player xp: %d " % player.score.experienceScore
		
	for medal in medal_data:
		
		# check that player does not already have this medal this round
		id = medal[0]
		if id in player.medals.roundMedals:
						
			if medal[2] == LIMIT_SINGLE:

				# already has medal, and can't get another one of this kind.
				continue
			elif medal[2] == LIMIT_MULTI:

				# if medal has multiple-times criteria, criterias have been changed and level should already match. no need to exit then.
				pass	
				
			else:
				print "Unsupported medal type parsing medal:", medal

			
		# check if criteria was met
		checkCriteria = medal[3]
		if not checkCriteria(player):
			continue
				
		# strip underscore
		idStr = medal[0]
		newLevel = 1
		if '_' in medal[0]:
			newLevel = int(idStr[idStr.find('_') + 1:])
			idStr = idStr[:idStr.find('_')]
			
			awardMedal(player, int(idStr), newLevel, medal[4], medal[5])
		else:		
			if id in player.medals.roundMedals:
				newLevel = player.medals.roundMedals[id] + 1	
			awardMedal(player, int(idStr), newLevel, medal[4], medal[5])
			
		player.medals.roundMedals[id] = newLevel

		if g_debug: print "New medal level", id,":",player.medals.roundMedals[id]



def checkRank(player):
	oldRank = player.score.rank

	if g_debug: print "rank: ", player.score.rank

	rankCriteria = None
	nextRank = player.score.rank

	if g_debug:
		print "player %d" % player.index
		

	if oldRank < len(rank_data):
		rankItem = rank_data[oldRank]
		rankCriteria = rankItem[2]
				
		if rankCriteria(player):
			nextRank = rankItem[0]

	
	if oldRank < nextRank:
		awardRank(player, nextRank)

				
def addScore(player, points):
	player.score.experienceScore += points
	onPlayerScore(player, points)
	if g_debug: print player.getName(), " has ", player.score.experienceScore, " XP"
		
		
def awardMedal(player, id, level, points, credits):
	if g_debug: print "Player %s have been awarded badge %d, level %d and %d xp" % (player.getName(), id, level, points)

	#Add score for medal
	addScore(player, points)

	bf2.gameLogic.sendMedalEvent(player, id, level, points, credits)


def awardRank(player, rank):
	if g_debug: print "checking player " + str(player.index)
	if player.index in sessionPlayerRankupCalls:
		if g_debug: print "retry count: " + str(sessionPlayerRankupCalls[ player.index ])
		if sessionPlayerRankupCalls[ player.index ] > 2:	# Don't do more than 3 retries
			if g_debug: print "ignoring player rankup due to too many retries"
			return

	totalScore = int(player.score.score - player.score.diffRankScore)
	if 'gsco' in player.medals.globalKeys:
		totalScore += int(player.medals.globalKeys['gsco'])

	totalExp = int(player.score.experienceScore)
	if 'expts' in player.medals.globalKeys:
		totalExp += int(player.medals.globalKeys['expts'])

	totalAwbPoints = int(player.score.awayBonusScore)
	if 'bnspt' in player.medals.globalKeys:
		totalAwbPoints += int(player.medals.globalKeys['bnspt'])

	if g_debug: print "Rank upgrade player %d to %d" % (player.index, player.score.rank)

	if host.pers_plrSetRank( player.getProfileId(), rank, player.score.score, totalScore, int(player.score.experienceScore), totalExp, int(player.score.awayBonusScore), totalAwbPoints ):
		if player.index in sessionPlayerRankupCalls:
			sessionPlayerRankupCalls[ player.index ] += 1
		else:
			sessionPlayerRankupCalls[ player.index ] = 1
		if g_debug: print "pers_plrSetRank() called successfully: " + str(sessionPlayerRankupCalls[ player.index ])


def onSetRankResponse(succeeded, player, data, roundScore, roundExp, roundAwb):
	if succeeded:
		bf2.gameLogic.sendRankEvent(player, int(data), player.score.score)
		player.score.rank = int(data)
		player.stats.roundRankup = 1

		if 'expts' in player.medals.globalKeys:
			player.medals.globalKeys['expts'] += roundExp

		if 'bnspt' in player.medals.globalKeys:
			player.medals.globalKeys['bnspt'] += roundAwb

		if 'crpt' in player.medals.globalKeys:
			player.medals.globalKeys['crpt'] += (roundScore - player.score.diffRankScore) + roundExp + roundAwb
		
		if 'gsco' in player.medals.globalKeys:
			player.medals.globalKeys['gsco'] += roundScore - player.score.diffRankScore
			
		#Set current scores to reflect the players score at the time of the rankup
		player.score.diffRankScore = roundScore
		
		player.score.experienceScoreIAR += roundExp
		player.score.awayBonusScoreIAR += roundAwb
		
		player.score.experienceScore = player.score.experienceScore - roundExp
		player.score.awayBonusScore = player.score.awayBonusScore - roundAwb
				
		sessionPlayerRankupCalls[ player.index ] = 0
		if g_debug: print "onSetRankResponse succeeded for player index:", player.index, " (rank: ", player.score.rank, ")"

	else:
		# Try again later (next score event)
		if g_debug: print "onSetRankResponse failed for player index: ", player.index, " (rank: ", player.score.rank, "): ", data

	
def onStatsResponse(succeeded, player, stats):
	if not succeeded:
		if player == None:
			playerIndex = "unknown"
		else:
			playerIndex = player.index
		if g_debug: print "Stats request failed for player ", playerIndex, ": ", stats
		return

	if not player: 
		if g_debug: print "No player for stats response."
		return

	if g_debug: print "Stats response received for player %d, size %d." % (player.index, len(stats))

	if "<html>" in stats or "server" not in stats:
		if g_debug: 
			print "The stats response seems wrong:"
			print stats
			print "<end-of-stats>"
		return
	
	# add medal values
	for key in globalKeysNeeded:
		if not key in stats:
			if g_debug: print "Key %s not found in stats response" % key
		else:
			value = host.pers_getStatsKeyVal(key, player.getProfileId())
			if value == "":
				if g_debug: 
					print "No value for stats key %s." % key
			else:
				try:
					player.medals.globalKeys[key] = int(value)
				except:
					print "Could not convert value: %s of key %s: to int." % (host.pers_getStatsKeyVal(key), key)

	#Update the awaybonus - needs to be in the stats object because of nonexisting medal_data on non ranked servers		
	if 'awybt' in player.medals.globalKeys:
		player.stats.awayBonusTimeLeft = player.medals.globalKeys['awybt']
	else:
		player.stats.awayBonusTimeLeft = 0

	#print stats
	
	# add rank
	if not 'rnk' in stats:
		if g_debug: print "Key %s not found in stats response" % 'rnk'
	else:
		rank = 0
		value = host.pers_getStatsKeyVal('rnk', player.getProfileId())
		if value == "":
			if g_debug: print "No value for rank."
		else:
			try:
				rank = int(value)
			except:
				print "Could not convert rank %s to int." % value
				
		if g_debug: print "Setting GSI rank %d for player %d" % (rank, player.index)

		player.score.rank = rank
		player.stats.rank = rank
		host.gs_handleRankChallenge(int(player.index), rank)
		
	# add dogtags
	if not 'pdt' in stats:
		if g_debug:
			print "Key %s not found in stats response" % 'pdt'
	else:
		dogtagCount = 0
		value = host.pers_getStatsKeyVal('pdt', player.getProfileId())
		if value == "":
			if g_debug: print "No value for total dogtag count."
		else:
			try:
				dogtagCount = int(value)
			except:
				print "Could not convert dogtag count %s to int." % value
		#set the total number of dogtags
		player.stats.dogtagCount = dogtagCount
		player.setTotalDogtagCount(player.stats.dogtagCount)
			
	
def getMedalEntry(key):
	for item in medal_data:
		if medalKey == item[0]:
			return item
	return None
	

	
# create faster medal-data lookup map
medalDataKeyLookup = {}
for item in medal_data:
	medalDataKeyLookup[item[0]] = item



def getMedalEntry(key):
	if key in medalDataKeyLookup:
		return medalDataKeyLookup[key]
	return None
	
	
	
def onAwardsResponse(succeeded, player, awards):
	if not succeeded:
		if player == None:
			playerIndex = "unknown"
		else:
			playerIndex = player.index
		
		if g_debug: 
			print "Medal request failed for player ", playerIndex, ": ", awards
		return
		
	if g_debug: print "Awards response received: ", awards
	
	if not player: 
		if g_debug: print "No player for medal response."
		return
		
	for a in awards:
		medalKey = str(a[0])
		
		# distinguish between 3 types of medal-entry:
		# 1. Regular medal with key like '123456', with only one level and can only be gotten once
		# 2. Medal with simple key like '123456', can be gotten multiple times, where criteria is changed depending on previous level
		# 3. Badge with key like '123456_1', that has individual medal entries per level
		
		item = getMedalEntry(medalKey)
		if item:
		
			if item[2] == LIMIT_SINGLE:
				# 1: store number of medals of this kind user already has from backend, and later report the new number
				player.medals.gsiMedals[medalKey] = int(a[1])
				player.medals.roundMedals[medalKey] = int(a[1])
			elif item[2] == LIMIT_MULTI:
				# 2: if we can get several medals of same kind, it has to be added by gamespy
				pass
				
			else:
				print "Unsupported medal type parsing medal:", item
			
		else:
			# 3: badge with individual per-level criterias
			if a[1] > 0:
				medalKey += '_' + str(a[1])
				
			item = getMedalEntry(medalKey)	
			
			if item:
				player.medals.gsiMedals[medalKey] = 1
				player.medals.roundMedals[medalKey] = 1
			else:
				if g_debug: print "Medal", medalKey,"not found in medal data."
	
	if g_debug: print "Player medals:", player.medals.gsiMedals



		
			
