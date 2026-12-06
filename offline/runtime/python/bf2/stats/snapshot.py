import host
import bf2.PlayerManager
import fpformat
from constants import *
from bf2 import g_debug
from bf2.stats.stats import getStatsMap, setStatsMap, getPlayerConnectionOrderIterator, setPlayerConnectionOrderIterator, roundArmies
from bf2.stats.medals import getMedalMap, setMedalMap



def init():
	if g_debug: print "Snapshot module initialized"



def invoke():

	snapShot = getSnapShot()
		
	# print in log
	if g_debug: 
		print snapShot
	
	if len(snapShot) > 0:
		host.pers_gamespyStatsNewGame()	
		host.pers_gamespyStatsSendSnapshotFinal(snapShot)
		host.pers_gamespyStatsEndGame()

	repackStatsVectors()
	


def repackStatsVectors():

	# remove disconnected players
	cleanoutStatsVector()
	cleanoutMedalsVector()
	
	# repack stats and medal vector so there are no holes. gamespy doesnt like holes.
	medalMap = getMedalMap()
	statsMap = getStatsMap()
	playerOrderIt = getPlayerConnectionOrderIterator()

	newOrderIterator = 0
	newStatsMap = {}
	newMedalMap = {}

	highestId = 0
	for id, statsItem in statsMap.iteritems():

		newStatsMap[newOrderIterator] = statsItem
		if id in medalMap:
			newMedalMap[newOrderIterator] = medalMap[id]

		statsItem.connectionOrderNr = newOrderIterator
		newOrderIterator += 1
		
	if g_debug: 
		print "Repacked stats map. Stats map size=%d. OrderIt changed from %d to %d" % (len(statsMap), playerOrderIt, newOrderIterator)

	setPlayerConnectionOrderIterator(newOrderIterator)
	setStatsMap(newStatsMap)
	setMedalMap(newMedalMap)
		
		

def cleanoutStatsVector():
	if g_debug: print "Cleaning out unconnected players from stats map"
	statsMap = getStatsMap()
	
	# remove disconnected players after snapshot was sent
	removeList = []
	for pid in statsMap:
		foundPlayer = False
		for p in bf2.playerManager.getPlayers():
			if p.stats == statsMap[pid]:
				foundPlayer = True
				break

		if not foundPlayer:
			removeList += [pid]

	for pid in removeList:
		if g_debug: 
			print "Removed player %d from stats." % pid
		del statsMap[pid]		



def cleanoutMedalsVector():
	if g_debug: print "Cleaning out unconnected players from medal map"
	medalMap = getMedalMap()
	
	# remove disconnected players after snapshot was sent
	removeList = []
	for pid in medalMap:
		foundPlayer = False
		for p in bf2.playerManager.getPlayers():
			if p.medals == medalMap[pid]:
				foundPlayer = True
				break

		if not foundPlayer:
			removeList += [pid]

	for pid in removeList:
		if g_debug: print "Removed player %d from medals." % pid
		del medalMap[pid]

	
	
def getSnapShot():
	if g_debug: print "assembling snapshot"
	snapShot = "\\"
			
	statsMap = getStatsMap()

	# remove zero vals
	zeroAllowedKeys = ('mvns', 'mvks', 'vmns', 'vmks')

	playerSnapShots = ""
	playerIndex = 0
	for sp in statsMap.itervalues():
		playerSnapShot = getPlayerSnapshot(sp, zeroAllowedKeys, playerIndex)
	
		transformedSnapShot = ""
		i = 0
		while i < len(playerSnapShot):
			i += 1
			key = ""
			while playerSnapShot[i] != "\\":
				key += playerSnapShot[i]
				i += 1

			i += 1
			value = ""
			while i < len(playerSnapShot) and playerSnapShot[i] != "\\":
				value += playerSnapShot[i]
				i += 1
	
			if value != "0" or key[:key.find('_')] in zeroAllowedKeys:
				keyVal = "\\" + key + "\\" + value
				transformedSnapShot += keyVal
				
		
		if len(transformedSnapShot) > 0:
			playerSnapShots += transformedSnapShot
			playerIndex += 1

	if g_debug: print 'num clients to base snap on: %d (%d of them was ignored)' % ( len(statsMap), len(statsMap) - playerIndex )

	if playerIndex == 0:
		return ""

	standardKeys = [
			("gm",		getGameModeId(bf2.serverSettings.getGameMode())),
			("m",		getMapId(bf2.serverSettings.getMapName())),
			("v",		"1.20"),
			("pc",		playerIndex),
			("guid",	host.pers_getServerGUID()),
			]

	# only send rwa key if there was a winner
	winner = bf2.gameLogic.getWinner()
	if winner != 0: 
		standardKeys += [("rwa", roundArmies[winner])]

	stdKeyVals = []
	for k in standardKeys:
		stdKeyVals.append ("\\".join((k[0], str(k[1]))))

	snapShot += "\\".join(stdKeyVals)

	snapShot += playerSnapShots
		
	return snapShot



def getPlayerSnapshot(playerStat, zeroAllowedKeys, playerIndex):

	# The player didn't spawn in...
	if playerStat.timePlayed == 0:
		return ""

	#Don't send negative score values to gamespy
	if playerStat.score < 0: playerStat.score = 0
	if playerStat.cmdScore < 0: playerStat.cmdScore = 0
	if playerStat.teamScore < 0:	playerStat.teamScore = 0
	if playerStat.skillScore < 0: playerStat.skillScore = 0
	if playerStat.localScore.experienceScore < 0: playerStat.localScore.experienceScore = 0
	if playerStat.localScore.awayBonusScore < 0: playerStat.localScore.awayBonusScore = 0
	if playerStat.localScore.experienceScoreIAR < 0: playerStat.localScore.experienceScoreIAR = 0
	if playerStat.localScore.awayBonusScoreIAR < 0: playerStat.localScore.awayBonusScoreIAR = 0
	
	globalScore = 0
	globalExpPoints = 0
	globalAwayBonus = 0

	if playerStat.medals:
		if 'gsco' in playerStat.medals.globalKeys:
			globalScore = playerStat.medals.globalKeys['gsco']
	
		if 'expts' in playerStat.medals.globalKeys:
			globalExpPoints = playerStat.medals.globalKeys['expts']
	
		if 'bnspt' in playerStat.medals.globalKeys:
			globalAwayBonus = playerStat.medals.globalKeys['bnspt']
	else:
		if g_debug: print "Player: ", playerStat.profileId, " has no medal data"

	playerKeys = 	[
			# Player general keys
			("pID", 		playerStat.profileId),
			("gsa",		host.pers_getPlayerToken(playerStat.profileId)),
			("pa",		playerStat.army),
			#("pt",		playerStat.team),
			("c",		playerStat.complete),
			("ip",		playerStat.ipaddr),
			("kck",		int(playerStat.timesKicked)),
			("ban",		int(playerStat.timesBanned)),
			("ctime",	int(playerStat.timePlayed)),
			
			# Player scoring keys
			("rs",		int(playerStat.score - playerStat.localScore.diffRankScore)),
			("ts",		int(playerStat.teamScore)),
			("ss", 		int(playerStat.skillScore)),
			("rank",		int(playerStat.rank)),
			("expts",		int(playerStat.localScore.experienceScore)),
			("awpts",		int(playerStat.localScore.awayBonusScore)),
			("eors", 		int(playerStat.score)),

			#Dual entry stuff
			("totgs",		int(globalScore)),
			("totxp",		int(globalExpPoints)),
			("totawb",	int(globalAwayBonus)),
			("eorxpts", 	int(playerStat.localScore.experienceScoreIAR + playerStat.localScore.experienceScore)),
			("eorawpts",	int(playerStat.localScore.awayBonusScoreIAR + playerStat.localScore.awayBonusScore)),

			("cpc",		int(playerStat.localScore.cpCaptures + playerStat.localScore.cpNeutralizes)),
			("cpa",		int(playerStat.localScore.cpAssists + playerStat.localScore.cpNeutralizeAssists)),
			("cpd",		int(playerStat.localScore.cpDefends)),
			("su",		int(playerStat.localScore.suicides)),
			("ks",		int(playerStat.longestKillStreak)),
			("ds",		int(playerStat.longestDeathStreak)),
			("ka",		int(playerStat.localScore.damageAssists)),
			
			#Player teamwork keys
			("he",		int(playerStat.localScore.heals)),
			("rev",		int(playerStat.localScore.revives)),
			("rep",		int(playerStat.localScore.repairs)),
			("rsp",		int(playerStat.localScore.ammos)),			
			("tre",		int(playerStat.localScore.targetAssists)),
			("drka",		int(playerStat.localScore.driverSpecials + playerStat.localScore.driverAssists)),
			("tmkl",		int(playerStat.teamkills)),
			("tmdg",		int(playerStat.localScore.teamDamages)),
			("tmvd",		int(playerStat.localScore.teamVehicleDamages)),
			("md",		int(playerStat.localScore.missilesDestroyed)),
			("dveh",		int(playerStat.localScore.disabledVehicles)),
			
			#Player titan keys
			("tgr",		int(playerStat.localScore.titanWeaponsRepaired)),
			("tdrps",		int(playerStat.localScore.titanDrops)),			
			("tas",		int(playerStat.localScore.titanAttackKills)),
			("tds",		int(playerStat.localScore.titanDefendKills)),
			("tad",		int(playerStat.localScore.titanAirDrops)),
			("tcd",		int(playerStat.localScore.titanPartsDestroyed)),
			("tcr",		int(playerStat.localScore.titanPartsRepaired)),	
			("tcrd",		int(playerStat.localScore.titanCoreDestroyed)),
			("tcrr",		int(playerStat.localScore.titanCoreRepaired)),
			("tgd",		int(playerStat.localScore.titanWeaponsDestroyed)),
			("td",		int(playerStat.localScore.titanDamage)),	
			("dgc",		int(playerStat.localScore.groundCannonsDestroyed)),
			("rgc",		int(playerStat.localScore.groundCannonsRepaired)),
						
			#Player Squad keys
			("slbcn",		int(playerStat.squadLeaderBeaconSpawns)),
			("slspn",		int(playerStat.squadLeaderSpawns)),
			("sluav",		int(playerStat.squadLeaderUAV)),
			("slpts",		int(playerStat.localScore.squadLeaderBonusScore)),

			#Player Commander keys
			("cs",		int(playerStat.cmdScore)),
				
			# Player activity keys
			("tco",		int(playerStat.timeAsCmd)),
			#("tcot",		int(playerStat.timeAsCmd) * int(getGameMode() == "gpm_ti")),
			("tsl",		int(playerStat.timeAsSql)),
			("tsm",		int(playerStat.timeInSquad - playerStat.timeAsSql)),
			("tlw",		int(playerStat.timePlayed - (playerStat.timeAsCmd + playerStat.timeInSquad))),
			
			#Player army keys
			("ta0",		int(playerStat.timeAsArmy[ARMY_EU])),
			("ta1",		int(playerStat.timeAsArmy[ARMY_PAC])),
			
			]
	
	# victims / victimizers
	statsMap = getStatsMap()
	
	#for p in playerStat.killedPlayer:
	#	if not p in statsMap:
	#		if g_debug: print "killedplayer_id victim connorder: ", playerStat.killedPlayer[p], " wasnt in statsmap!"
	#	else:
	#		playerKeys.append(("mvns", str(statsMap[p].profileId)))
	#		playerKeys.append(("mvks", str(playerStat.killedPlayer[p])))

	#for p in playerStat.killedByPlayer:
	#	if not p in statsMap:
	#		if g_debug: print "killedBYplayer_id victim connorder: ", playerStat.killedByPlayer[p], " wasnt in statsmap!"
	#	else:
	#		playerKeys.append(("vmns", str(statsMap[p].profileId)))
	#		playerKeys.append(("vmks", str(playerStat.killedByPlayer[p])))

	#Dogtags
	#playerKeys.append(("dte, int(len(playerStat.dogTags))))

	for p in playerStat.dogTags:
		if not p in statsMap:
			if g_debug: print "doTag_id victim connorder: ", playerStat.dogTags[p], " wasnt in statsmap!"
		else:
			playerKeys.append((("dte" + str(statsMap[p].profileId)), str(playerStat.dogTags[p])))

	keyvals = []
	for k in playerKeys:
		if k[1] == 0 and k[0] not in zeroAllowedKeys:
			continue
		keyvals.append ("\\".join((k[0], str(k[1]))))

	playerSnapShot = "\\".join(keyvals)

					
	# medals
	medalsSnapShot = ""
	if playerStat.medals:
		medalsSnapShot = playerStat.medals.getSnapShot()

	# vehicles
	vehicleKeys = 	[
			("tv0",		int(playerStat.vehicles[VEHICLE_TYPE_MEC].timeInObject)),
			("tv1",		int(playerStat.vehicles[VEHICLE_TYPE_APC].timeInObject)),
			("tv2",		int(playerStat.vehicles[VEHICLE_TYPE_TANK].timeInObject)),
			("tv3",		int(playerStat.vehicles[VEHICLE_TYPE_ANTI_AIR].timeInObject)),
			("tv4",		int(playerStat.vehicles[VEHICLE_TYPE_TRANSP_AIR].timeInObject)),
			("tv5",		int(playerStat.vehicles[VEHICLE_TYPE_TITAN].timeInObject)),
			("tv6",		int(playerStat.vehicles[VEHICLE_TYPE_FAAV].timeInObject)),
			("tv7",		int(playerStat.vehicles[VEHICLE_TYPE_GDEF].timeInObject)),
			("tv8",		int(playerStat.vehicles[VEHICLE_TYPE_PARACHUTE].timeInObject)),
			("tv9",		int(playerStat.vehicles[VEHICLE_TYPE_SOLDIER].timeInObject)),
			("tv10",	int(playerStat.vehicles[VEHICLE_TYPE_ATTACK_AIR].timeInObject)),
			("tv11",	int(playerStat.vehicles[VEHICLE_TYPE_POD].timeInObject)),
			("tv12",	int(playerStat.vehicles[VEHICLE_TYPE_TITAN_AA].timeInObject)),
			("tv13",	int(playerStat.vehicles[VEHICLE_TYPE_TITAN_GDEF].timeInObject)),
			("tv14",	int(playerStat.vehicles[VEHICLE_TYPE_IFV].timeInObject)),
			("tv15",	int(playerStat.vehicles[VEHICLE_TYPE_HOVER_FAV].timeInObject)),
			
			("kv0",		playerStat.vehicles[VEHICLE_TYPE_MEC].kills),
			("kv1",		playerStat.vehicles[VEHICLE_TYPE_APC].kills),
			("kv2",		playerStat.vehicles[VEHICLE_TYPE_TANK].kills),
			("kv3",		playerStat.vehicles[VEHICLE_TYPE_ANTI_AIR].kills),
			("kv4",		playerStat.vehicles[VEHICLE_TYPE_TRANSP_AIR].kills),
			("kv5",		playerStat.vehicles[VEHICLE_TYPE_TITAN].kills),
			("kv6",		playerStat.vehicles[VEHICLE_TYPE_FAAV].kills),
			("kv7",		playerStat.vehicles[VEHICLE_TYPE_GDEF].kills),
			("kv8",		playerStat.vehicles[VEHICLE_TYPE_PARACHUTE].kills),
			("kv9",		playerStat.vehicles[VEHICLE_TYPE_SOLDIER].kills),
			("kv10",	playerStat.vehicles[VEHICLE_TYPE_ATTACK_AIR].kills),
			("kv11",	int(playerStat.vehicles[VEHICLE_TYPE_POD].kills)),
			("kv12",	int(playerStat.vehicles[VEHICLE_TYPE_TITAN_AA].kills)),
			("kv13",	int(playerStat.vehicles[VEHICLE_TYPE_TITAN_GDEF].kills)),
			("kv14",	int(playerStat.vehicles[VEHICLE_TYPE_IFV].kills)),
			("kv15",	int(playerStat.vehicles[VEHICLE_TYPE_HOVER_FAV].kills)),
			
			("dv0",		playerStat.vehicles[VEHICLE_TYPE_MEC].killedBy),
			("dv1",		playerStat.vehicles[VEHICLE_TYPE_APC].killedBy),
			("dv2",		playerStat.vehicles[VEHICLE_TYPE_TANK].killedBy),
			("dv3",		playerStat.vehicles[VEHICLE_TYPE_ANTI_AIR].killedBy),
			("dv4",		playerStat.vehicles[VEHICLE_TYPE_TRANSP_AIR].killedBy),
			("dv5",		playerStat.vehicles[VEHICLE_TYPE_TITAN].killedBy),
			("dv6",		playerStat.vehicles[VEHICLE_TYPE_FAAV].killedBy),
			("dv7",		playerStat.vehicles[VEHICLE_TYPE_GDEF].killedBy),
			("dv8",		playerStat.vehicles[VEHICLE_TYPE_PARACHUTE].killedBy),
			("dv9",		playerStat.vehicles[VEHICLE_TYPE_SOLDIER].killedBy),
			("dv10",	playerStat.vehicles[VEHICLE_TYPE_ATTACK_AIR].killedBy),
			("dv11",	int(playerStat.vehicles[VEHICLE_TYPE_POD].killedBy)),
			("dv12",	int(playerStat.vehicles[VEHICLE_TYPE_TITAN_AA].killedBy)),
			("dv13",	int(playerStat.vehicles[VEHICLE_TYPE_TITAN_GDEF].killedBy)),
			("dv14",	int(playerStat.vehicles[VEHICLE_TYPE_IFV].killedBy)),
			("dv15",	int(playerStat.vehicles[VEHICLE_TYPE_HOVER_FAV].killedBy)),

			("kvr0",	playerStat.vehicles[VEHICLE_TYPE_MEC].roadKills),
			("kvr1",	playerStat.vehicles[VEHICLE_TYPE_APC].roadKills),
			("kvr2",	playerStat.vehicles[VEHICLE_TYPE_TANK].roadKills),
			("kvr3",	playerStat.vehicles[VEHICLE_TYPE_ANTI_AIR].roadKills),
			("kvr4",	playerStat.vehicles[VEHICLE_TYPE_TRANSP_AIR].roadKills),
			("kvr5",	playerStat.vehicles[VEHICLE_TYPE_TITAN].roadKills),
			("kvr6",	playerStat.vehicles[VEHICLE_TYPE_FAAV].roadKills),
			("kvr7",	playerStat.vehicles[VEHICLE_TYPE_GDEF].roadKills),
			("kvr8",	playerStat.vehicles[VEHICLE_TYPE_PARACHUTE].roadKills),
			("kvr9",	playerStat.vehicles[VEHICLE_TYPE_SOLDIER].roadKills),
			("kvr10",	playerStat.vehicles[VEHICLE_TYPE_ATTACK_AIR].roadKills),
			("kvr11",	int(playerStat.vehicles[VEHICLE_TYPE_POD].roadKills)),
			("kvr12",	int(playerStat.vehicles[VEHICLE_TYPE_TITAN_AA].roadKills)),
			("kvr13",	int(playerStat.vehicles[VEHICLE_TYPE_TITAN_GDEF].roadKills)),
			("kvr14",	int(playerStat.vehicles[VEHICLE_TYPE_IFV].roadKills)),
			("kvr15",	int(playerStat.vehicles[VEHICLE_TYPE_HOVER_FAV].roadKills)),
			
			("drstv0",	playerStat.vehicles[VEHICLE_TYPE_MEC].destroyed),
			("drstv1",	playerStat.vehicles[VEHICLE_TYPE_APC].destroyed),
			("drstv2",	playerStat.vehicles[VEHICLE_TYPE_TANK].destroyed),
			("drstv3",	playerStat.vehicles[VEHICLE_TYPE_ANTI_AIR].destroyed),
			("drstv4",	playerStat.vehicles[VEHICLE_TYPE_TRANSP_AIR].destroyed),
			("drstv5",	playerStat.vehicles[VEHICLE_TYPE_TITAN].destroyed),
			("drstv6",	playerStat.vehicles[VEHICLE_TYPE_FAAV].destroyed),
			("drstv7",	playerStat.vehicles[VEHICLE_TYPE_GDEF].destroyed),
			("drstv8",	playerStat.vehicles[VEHICLE_TYPE_PARACHUTE].destroyed),
			("drstv9",	playerStat.vehicles[VEHICLE_TYPE_SOLDIER].destroyed),
			("drstv10",	playerStat.vehicles[VEHICLE_TYPE_ATTACK_AIR].destroyed),
			("drstv11",	int(playerStat.vehicles[VEHICLE_TYPE_POD].destroyed)),
			("drstv12",	int(playerStat.vehicles[VEHICLE_TYPE_TITAN_AA].destroyed)),
			("drstv13",	int(playerStat.vehicles[VEHICLE_TYPE_TITAN_GDEF].destroyed)),
			("drstv14",	int(playerStat.vehicles[VEHICLE_TYPE_IFV].destroyed)),
			("drstv15",	int(playerStat.vehicles[VEHICLE_TYPE_HOVER_FAV].destroyed)),


			]

	vehkeyvals = []
	for k in vehicleKeys:
		if k[1] == 0 and not k[0] in zeroAllowedKeys: 
			continue
		vehkeyvals.append ("\\".join((k[0], str(k[1]))))

	vehicleSnapShot = "\\".join(vehkeyvals)
	
	# kits
	kitKeys = 	[
			("tk0",		int(playerStat.kits[KIT_TYPE_RECON].timeInObject)),
			("tk1",		int(playerStat.kits[KIT_TYPE_ASSAULT].timeInObject)),
			("tk2",		int(playerStat.kits[KIT_TYPE_ANTI_VEHICLE].timeInObject)),
			("tk3",		int(playerStat.kits[KIT_TYPE_SUPPORT].timeInObject)),
					
			("kk0",		playerStat.kits[KIT_TYPE_RECON].kills),
			("kk1",		playerStat.kits[KIT_TYPE_ASSAULT].kills),
			("kk2",		playerStat.kits[KIT_TYPE_ANTI_VEHICLE].kills),
			("kk3",		playerStat.kits[KIT_TYPE_SUPPORT].kills),
		
			("dk0",		playerStat.kits[KIT_TYPE_RECON].deaths),
			("dk1",		playerStat.kits[KIT_TYPE_ASSAULT].deaths),
			("dk2",		playerStat.kits[KIT_TYPE_ANTI_VEHICLE].deaths),
			("dk3",		playerStat.kits[KIT_TYPE_SUPPORT].deaths),
			]

	kitkeyvals = []
	for k in kitKeys:
		if k[1] == 0: 
			continue
		kitkeyvals.append ("\\".join((k[0], str(k[1]))))

	kitSnapShot = "\\".join(kitkeyvals)
	
	
	# weapons
	weaponKeys = 	[
			("tw0",		int(playerStat.weapons[WEAPON_TYPE_PAC_SNIPER].timeInObject)),
			("tw1",		int(playerStat.weapons[WEAPON_TYPE_PAC_AR].timeInObject)),
			("tw2",		int(playerStat.weapons[WEAPON_TYPE_PAC_AV].timeInObject)),
			("tw3",		int(playerStat.weapons[WEAPON_TYPE_PAC_SMG].timeInObject)),
			("tw4",		int(playerStat.weapons[WEAPON_TYPE_PAC_LMG].timeInObject)),
			("tw5",		int(playerStat.weapons[WEAPON_TYPE_PAC_PISTOL].timeInObject)),
			("tw6",		int(playerStat.weapons[WEAPON_TYPE_EU_SNIPER].timeInObject)),
			("tw7",		int(playerStat.weapons[WEAPON_TYPE_EU_AR].timeInObject)),
			("tw8",		int(playerStat.weapons[WEAPON_TYPE_EU_AV].timeInObject)),
			("tw9",		int(playerStat.weapons[WEAPON_TYPE_EU_SMG].timeInObject)),
			("tw10",	int(playerStat.weapons[WEAPON_TYPE_EU_LMG].timeInObject)),
			("tw11",	int(playerStat.weapons[WEAPON_TYPE_EU_PISTOL].timeInObject)),
			("tw12",	int(playerStat.weapons[WEAPON_TYPE_KNIFE].timeInObject)),
			("tw13",	int(playerStat.weapons[WEAPON_TYPE_CARBINE].timeInObject)),
			("tw14",	int(playerStat.weapons[WEAPON_TYPE_ADV_SNIPER].timeInObject)),
			("tw15",	int(playerStat.weapons[WEAPON_TYPE_HEAVY_AR].timeInObject)),			
			("tw16",	int(playerStat.weapons[WEAPON_TYPE_LIGHT_AR].timeInObject)),			
			("tw17",	int(playerStat.weapons[WEAPON_TYPE_HEAVY_AV].timeInObject)),			
			("tw18",	int(playerStat.weapons[WEAPON_TYPE_UNLOCK_SMG].timeInObject)),
			("tw19",	int(playerStat.weapons[WEAPON_TYPE_UNLOCK_LMG].timeInObject)),
			("tw20",	int(playerStat.weapons[WEAPON_TYPE_AUTO_SHOTGUN].timeInObject)),
			("tw21",	int(playerStat.weapons[WEAPON_TYPE_MINE].timeInObject)),
			("tw22",	int(playerStat.weapons[WEAPON_TYPE_GRENADE].timeInObject)),
			("tw23",	int(playerStat.weapons[WEAPON_TYPE_C4].timeInObject)),
			("tw24",	int(playerStat.weapons[WEAPON_TYPE_CLAYMORE].timeInObject)),
			("tw25",	int(playerStat.weapons[WEAPON_TYPE_RIFLE_ROCKET].timeInObject)),
			("tw26",	int(playerStat.weapons[WEAPON_TYPE_SENTRY_GUN].timeInObject)),
			("tw27",	int(playerStat.weapons[WEAPON_TYPE_SENTRY_DRONE].timeInObject)),
			("tw28",	int(playerStat.weapons[WEAPON_TYPE_GROUND_CANNON].timeInObject)),
			("tw29",	int(playerStat.weapons[WEAPON_TYPE_TITAN_CANNON].timeInObject)),
			("tw30",	int(playerStat.weapons[WEAPON_TYPE_VEHICLE_AA].timeInObject)),
			("tw31",	int(playerStat.weapons[WEAPON_TYPE_EXPLOSIVE_ROUNDS_SHOTGUN].timeInObject)),

			("te0",		int(playerStat.weapons[WEAPON_TYPE_SHOCKPADDLES].timeInObject)),
			("te1",		int(playerStat.weapons[WEAPON_TYPE_WRENCH].timeInObject)),
			("te2",		int(playerStat.weapons[WEAPON_TYPE_MEDIC_PACK].timeInObject)),
			("te3",		int(playerStat.weapons[WEAPON_TYPE_CAMOUFLAGE].timeInObject)),
			("te4",		int(playerStat.weapons[WEAPON_TYPE_FLIPPER_MINE	].timeInObject)),
			("te5",		int(playerStat.weapons[WEAPON_TYPE_MEDIC_HUB].timeInObject)),
			("te6",		int(playerStat.weapons[WEAPON_TYPE_AMMO_HUB].timeInObject)),
			("te7",		int(playerStat.weapons[WEAPON_TYPE_BEACON].timeInObject)),
			("te8",		int(playerStat.weapons[WEAPON_TYPE_SONAR].timeInObject)),
			("te9",		int(playerStat.weapons[WEAPON_TYPE_RECON_DRONE].timeInObject)),
			("te10",	int(playerStat.weapons[WEAPON_TYPE_EMP_GRENADE].timeInObject)),
			("te11",	int(playerStat.weapons[WEAPON_TYPE_EMP_MINE].timeInObject)),
			("te12",	int(playerStat.weapons[WEAPON_TYPE_DECOY].timeInObject)),
			("te13",	int(playerStat.weapons[WEAPON_TYPE_THROW_MEDPACK].timeInObject)),
			("te14",	int(playerStat.weapons[WEAPON_TYPE_MINE_BAIT].timeInObject)),
			("te15",	int(playerStat.weapons[WEAPON_TYPE_INFANTRY_SONAR].timeInObject)),
		
			#("twk0",	int(playerStat.weapons[WEAPON_TYPE_PAC_SNIPER].timeInKit)),
			#("twk1",	int(playerStat.weapons[WEAPON_TYPE_PAC_AR].timeInKit)),
			#("twk2",	int(playerStat.weapons[WEAPON_TYPE_PAC_AV].timeInKit)),
			#("twk3",	int(playerStat.weapons[WEAPON_TYPE_PAC_SMG].timeInKit)),
			#("twk4",	int(playerStat.weapons[WEAPON_TYPE_PAC_LMG].timeInKit)),
			#("twk5",	int(playerStat.weapons[WEAPON_TYPE_PAC_PISTOL].timeInKit)),
			#("twk6",	int(playerStat.weapons[WEAPON_TYPE_EU_SNIPER].timeInKit)),
			#("twk7",	int(playerStat.weapons[WEAPON_TYPE_EU_AR].timeInKit)),
			#("twk8",	int(playerStat.weapons[WEAPON_TYPE_EU_AV].timeInKit)),
			#("twk9",	int(playerStat.weapons[WEAPON_TYPE_EU_SMG].timeInKit)),
			#("twk10",	int(playerStat.weapons[WEAPON_TYPE_EU_LMG].timeInKit)),
			#("twk11",	int(playerStat.weapons[WEAPON_TYPE_EU_PISTOL].timeInKit)),
			#("twk12",	int(playerStat.weapons[WEAPON_TYPE_KNIFE].timeInKit)),
			#("twk13",	int(playerStat.weapons[WEAPON_TYPE_CARBINE].timeInKit)),
			#("twk14",	int(playerStat.weapons[WEAPON_TYPE_ADV_SNIPER].timeInKit)),
			#("twk15",	int(playerStat.weapons[WEAPON_TYPE_HEAVY_AR].timeInKit)),			
			#("twk16",	int(playerStat.weapons[WEAPON_TYPE_LIGHT_AR].timeInKit)),			
			#("twk17",	int(playerStat.weapons[WEAPON_TYPE_HEAVY_AV].timeInKit)),			
			#("twk18",	int(playerStat.weapons[WEAPON_TYPE_UNLOCK_SMG].timeInKit)),
			#("twk19",	int(playerStat.weapons[WEAPON_TYPE_UNLOCK_LMG].timeInKit)),
			#("twk20",	int(playerStat.weapons[WEAPON_TYPE_AUTO_SHOTGUN].timeInKit)),
			#("twk21",	int(playerStat.weapons[WEAPON_TYPE_MINE].timeInKit)),
			#("twk22",	int(playerStat.weapons[WEAPON_TYPE_GRENADE].timeInKit)),
			#("twk23",	int(playerStat.weapons[WEAPON_TYPE_C4].timeInKit)),
			#("twk24",	int(playerStat.weapons[WEAPON_TYPE_CLAYMORE].timeInKit)),
			#("twk25",	int(playerStat.weapons[WEAPON_TYPE_RIFLE_ROCKET].timeInKit)),
			#("twk26",	int(playerStat.weapons[WEAPON_TYPE_SENTRY_GUN].timeInKit)),
			#("twk27",	int(playerStat.weapons[WEAPON_TYPE_SENTRY_DRONE].timeInKit)),
			#("twk28",	int(playerStat.weapons[WEAPON_TYPE_GROUND_CANNON].timeInKit)),
			#("twk29",	int(playerStat.weapons[WEAPON_TYPE_TITAN_CANNON].timeInKit)),
			#("twk30",	int(playerStat.weapons[WEAPON_TYPE_VEHICLE_AA].timeInKit)),
			#("twk31",	int(playerStat.weapons[WEAPON_TYPE_EXPLOSIVE_ROUNDS_SHOTGUN].timeInKit)),

			#("tek0",	int(playerStat.weapons[WEAPON_TYPE_SHOCKPADDLES].timeInKit)),
			#("tek1",	int(playerStat.weapons[WEAPON_TYPE_WRENCH].timeInKit)),
			#("tek2",	int(playerStat.weapons[WEAPON_TYPE_MEDIC_PACK].timeInKit)),
			#("tek3",	int(playerStat.weapons[WEAPON_TYPE_CAMOUFLAGE].timeInKit)),
			#("tek4",	int(playerStat.weapons[WEAPON_TYPE_FLIPPER_MINE].timeInKit)),
			#("tek5",	int(playerStat.weapons[WEAPON_TYPE_MEDIC_HUB].timeInKit)),
			#("tek6",	int(playerStat.weapons[WEAPON_TYPE_AMMO_HUB].timeInKit)),
			#("tek7",	int(playerStat.weapons[WEAPON_TYPE_BEACON].timeInKit)),
			#("tek8",	int(playerStat.weapons[WEAPON_TYPE_SONAR].timeInKit)),
			#("tek9",	int(playerStat.weapons[WEAPON_TYPE_RECON_DRONE].timeInKit)),
			#("tek10",	int(playerStat.weapons[WEAPON_TYPE_EMP_GRENADE].timeInKit)),
			#("tek11",	int(playerStat.weapons[WEAPON_TYPE_EMP_MINE].timeInKit)),
			#("tek12",	int(playerStat.weapons[WEAPON_TYPE_DECOY].timeInKit)),
			#("tek13",	int(playerStat.weapons[WEAPON_TYPE_THROW_MEDPACK].timeInKit)),
			#("tek14",	int(playerStat.weapons[WEAPON_TYPE_MINE_BAIT].timeInKit)),
			#("tek15",	int(playerStat.weapons[WEAPON_TYPE_INFANTRY_SONAR].timeInKit)),
	

			("kw0",		playerStat.weapons[WEAPON_TYPE_PAC_SNIPER].kills),
			("kw1",		playerStat.weapons[WEAPON_TYPE_PAC_AR].kills),
			("kw2",		playerStat.weapons[WEAPON_TYPE_PAC_AV].kills),
			("kw3",		playerStat.weapons[WEAPON_TYPE_PAC_SMG].kills),
			("kw4",		playerStat.weapons[WEAPON_TYPE_PAC_LMG].kills),
			("kw5",		playerStat.weapons[WEAPON_TYPE_PAC_PISTOL].kills),
			("kw6",		playerStat.weapons[WEAPON_TYPE_EU_SNIPER].kills),
			("kw7",		playerStat.weapons[WEAPON_TYPE_EU_AR].kills),
			("kw8",		playerStat.weapons[WEAPON_TYPE_EU_AV].kills),
			("kw9",		playerStat.weapons[WEAPON_TYPE_EU_SMG].kills),
			("kw10",	playerStat.weapons[WEAPON_TYPE_EU_LMG].kills),
			("kw11",	playerStat.weapons[WEAPON_TYPE_EU_PISTOL].kills),
			("kw12",	playerStat.weapons[WEAPON_TYPE_KNIFE].kills),
			("kw13",	playerStat.weapons[WEAPON_TYPE_CARBINE].kills),
			("kw14",	playerStat.weapons[WEAPON_TYPE_ADV_SNIPER].kills),
			("kw15",	playerStat.weapons[WEAPON_TYPE_HEAVY_AR].kills),			
			("kw16",	playerStat.weapons[WEAPON_TYPE_LIGHT_AR].kills),			
			("kw17",	playerStat.weapons[WEAPON_TYPE_HEAVY_AV].kills),			
			("kw18",	playerStat.weapons[WEAPON_TYPE_UNLOCK_SMG].kills),
			("kw19",	playerStat.weapons[WEAPON_TYPE_UNLOCK_LMG].kills),
			("kw20",	playerStat.weapons[WEAPON_TYPE_AUTO_SHOTGUN].kills),
			("kw21",	playerStat.weapons[WEAPON_TYPE_MINE].kills),
			("kw22",	playerStat.weapons[WEAPON_TYPE_GRENADE].kills),
			("kw23",	playerStat.weapons[WEAPON_TYPE_C4].kills),
			("kw24",	playerStat.weapons[WEAPON_TYPE_CLAYMORE].kills),
			("kw25",	playerStat.weapons[WEAPON_TYPE_RIFLE_ROCKET].kills),
			("kw26",	playerStat.weapons[WEAPON_TYPE_SENTRY_GUN].kills),
			("kw27",	playerStat.weapons[WEAPON_TYPE_SENTRY_DRONE].kills),
			("kw28",	playerStat.weapons[WEAPON_TYPE_GROUND_CANNON].kills),
			("kw29",	playerStat.weapons[WEAPON_TYPE_TITAN_CANNON].kills),
			("kw30",	playerStat.weapons[WEAPON_TYPE_VEHICLE_AA].kills),
			("kw31",	playerStat.weapons[WEAPON_TYPE_EXPLOSIVE_ROUNDS_SHOTGUN].kills),

			("ke0",		playerStat.weapons[WEAPON_TYPE_SHOCKPADDLES].kills),
			#("ke1",	playerStat.weapons[WEAPON_TYPE_WRENCH].kills),
			#("ke2",	playerStat.weapons[WEAPON_TYPE_MEDIC_PACK].kills),
			#("ke3",	playerStat.weapons[WEAPON_TYPE_CAMOUFLAGE].kills),
			("ke4",		playerStat.weapons[WEAPON_TYPE_FLIPPER_MINE].kills),
			#("ke5",	playerStat.weapons[WEAPON_TYPE_MEDIC_HUB].kills),
			#("ke6",	playerStat.weapons[WEAPON_TYPE_AMMO_HUB].kills),
			#("ke7",	playerStat.weapons[WEAPON_TYPE_BEACON].kills),
			#("ke8",	playerStat.weapons[WEAPON_TYPE_SONAR].kills),
			("ke9",		playerStat.weapons[WEAPON_TYPE_RECON_DRONE].kills),
			#("ke10",	playerStat.weapons[WEAPON_TYPE_EMP_GRENADE].kills),
			#("ke11",	playerStat.weapons[WEAPON_TYPE_EMP_MINE].kills),
			#("ke12",	playerStat.weapons[WEAPON_TYPE_DECOY].kills),
			#("ke13",	playerStat.weapons[WEAPON_TYPE_THROW_MEDPACK].kills),
			("ke14",	playerStat.weapons[WEAPON_TYPE_MINE_BAIT].kills),
			#("ke15",	playerStat.weapons[WEAPON_TYPE_INFANTRY_SONAR].kills),
	
			("dw0",		playerStat.weapons[WEAPON_TYPE_PAC_SNIPER].killedBy),
			("dw1",		playerStat.weapons[WEAPON_TYPE_PAC_AR].killedBy),
			("dw2",		playerStat.weapons[WEAPON_TYPE_PAC_AV].killedBy),
			("dw3",		playerStat.weapons[WEAPON_TYPE_PAC_SMG].killedBy),
			("dw4",		playerStat.weapons[WEAPON_TYPE_PAC_LMG].killedBy),
			("dw5",		playerStat.weapons[WEAPON_TYPE_PAC_PISTOL].killedBy),
			("dw6",		playerStat.weapons[WEAPON_TYPE_EU_SNIPER].killedBy),
			("dw7",		playerStat.weapons[WEAPON_TYPE_EU_AR].killedBy),
			("dw8",		playerStat.weapons[WEAPON_TYPE_EU_AV].killedBy),
			("dw9",		playerStat.weapons[WEAPON_TYPE_EU_SMG].killedBy),
			("dw10",	playerStat.weapons[WEAPON_TYPE_EU_LMG].killedBy),
			("dw11",	playerStat.weapons[WEAPON_TYPE_EU_PISTOL].killedBy),
			("dw12",	playerStat.weapons[WEAPON_TYPE_KNIFE].killedBy),
			("dw13",	playerStat.weapons[WEAPON_TYPE_CARBINE].killedBy),
			("dw14",	playerStat.weapons[WEAPON_TYPE_ADV_SNIPER].killedBy),
			("dw15",	playerStat.weapons[WEAPON_TYPE_HEAVY_AR].killedBy),			
			("dw16",	playerStat.weapons[WEAPON_TYPE_LIGHT_AR].killedBy),			
			("dw17",	playerStat.weapons[WEAPON_TYPE_HEAVY_AV].killedBy),			
			("dw18",	playerStat.weapons[WEAPON_TYPE_UNLOCK_SMG].killedBy),
			("dw19",	playerStat.weapons[WEAPON_TYPE_UNLOCK_LMG].killedBy),
			("dw20",	playerStat.weapons[WEAPON_TYPE_AUTO_SHOTGUN].killedBy),
			("dw21",	playerStat.weapons[WEAPON_TYPE_MINE].killedBy),
			("dw22",	playerStat.weapons[WEAPON_TYPE_GRENADE].killedBy),
			("dw23",	playerStat.weapons[WEAPON_TYPE_C4].killedBy),
			("dw24",	playerStat.weapons[WEAPON_TYPE_CLAYMORE].killedBy),
			("dw25",	playerStat.weapons[WEAPON_TYPE_RIFLE_ROCKET].killedBy),
			("dw26",	playerStat.weapons[WEAPON_TYPE_SENTRY_GUN].killedBy),
			("dw27",	playerStat.weapons[WEAPON_TYPE_SENTRY_DRONE].killedBy),
			("dw28",	playerStat.weapons[WEAPON_TYPE_GROUND_CANNON].killedBy),
			("dw29",	playerStat.weapons[WEAPON_TYPE_TITAN_CANNON].killedBy),
			("dw30",	playerStat.weapons[WEAPON_TYPE_VEHICLE_AA].killedBy),
			("dw31",	playerStat.weapons[WEAPON_TYPE_EXPLOSIVE_ROUNDS_SHOTGUN].killedBy),

			("de0",		playerStat.weapons[WEAPON_TYPE_SHOCKPADDLES].killedBy),
			#("de1",	playerStat.weapons[WEAPON_TYPE_WRENCH].killedBy),
			#("de2",	playerStat.weapons[WEAPON_TYPE_MEDIC_PACK].killedBy),
			#("de3",	playerStat.weapons[WEAPON_TYPE_CAMOUFLAGE].killedBy),
			("de4",		playerStat.weapons[WEAPON_TYPE_FLIPPER_MINE].killedBy),
			#("de5",	playerStat.weapons[WEAPON_TYPE_MEDIC_HUB].killedBy),
			#("de6",	playerStat.weapons[WEAPON_TYPE_AMMO_HUB].killedBy),
			#("de7",	playerStat.weapons[WEAPON_TYPE_BEACON].killedBy),
			#("de8",	playerStat.weapons[WEAPON_TYPE_SONAR].killedBy),
			("de9",		playerStat.weapons[WEAPON_TYPE_RECON_DRONE].killedBy),
			#("de10",	playerStat.weapons[WEAPON_TYPE_EMP_GRENADE].killedBy),
			#("de11",	playerStat.weapons[WEAPON_TYPE_EMP_MINE].killedBy),
			#("de12",	playerStat.weapons[WEAPON_TYPE_DECOY].killedBy),
			#("de13",	playerStat.weapons[WEAPON_TYPE_THROW_MEDPACK].killedBy),
			("de14",	playerStat.weapons[WEAPON_TYPE_MINE_BAIT].killedBy),
			#("de15",	playerStat.weapons[WEAPON_TYPE_INFANTRY_SONAR].killedBy),
				
			("dse10",	playerStat.weapons[WEAPON_TYPE_EMP_GRENADE].disabledBy),
			("dse11",	playerStat.weapons[WEAPON_TYPE_EMP_MINE].disabledBy),
			
			#("sw0",		playerStat.weapons[WEAPON_TYPE_PAC_SNIPER].bulletsFired),
			#("sw1",		playerStat.weapons[WEAPON_TYPE_PAC_AR].bulletsFired),
			#("sw2",		playerStat.weapons[WEAPON_TYPE_PAC_AV].bulletsFired),
			#("sw3",		playerStat.weapons[WEAPON_TYPE_PAC_SMG].bulletsFired),
			#("sw4",		playerStat.weapons[WEAPON_TYPE_PAC_LMG].bulletsFired),
			#("sw5",		playerStat.weapons[WEAPON_TYPE_PAC_PISTOL].bulletsFired),
			#("sw6",		playerStat.weapons[WEAPON_TYPE_EU_SNIPER].bulletsFired),
			#("sw7",		playerStat.weapons[WEAPON_TYPE_EU_AR].bulletsFired),
			#("sw8",		playerStat.weapons[WEAPON_TYPE_EU_AV].bulletsFired),
			#("sw9",		playerStat.weapons[WEAPON_TYPE_EU_SMG].bulletsFired),
			#("sw10",	playerStat.weapons[WEAPON_TYPE_EU_LMG].bulletsFired),
			#("sw11",	playerStat.weapons[WEAPON_TYPE_EU_PISTOL].bulletsFired),
			#("sw12",	playerStat.weapons[WEAPON_TYPE_KNIFE].bulletsFired),
			#("sw13",	playerStat.weapons[WEAPON_TYPE_CARBINE].bulletsFired),
			#("sw14",	playerStat.weapons[WEAPON_TYPE_ADV_SNIPER].bulletsFired),
			#("sw15",	playerStat.weapons[WEAPON_TYPE_HEAVY_AR].bulletsFired),			
			#("sw16",	playerStat.weapons[WEAPON_TYPE_LIGHT_AR].bulletsFired),			
			#("sw17",	playerStat.weapons[WEAPON_TYPE_HEAVY_AV].bulletsFired),			
			#("sw18",	playerStat.weapons[WEAPON_TYPE_UNLOCK_SMG].bulletsFired),
			#("sw19",	playerStat.weapons[WEAPON_TYPE_UNLOCK_LMG].bulletsFired),
			#("sw20",	playerStat.weapons[WEAPON_TYPE_AUTO_SHOTGUN].bulletsFired),
			#("sw21",	playerStat.weapons[WEAPON_TYPE_MINE].bulletsFired),
			#("sw22",	playerStat.weapons[WEAPON_TYPE_GRENADE].bulletsFired),
			#("sw23",	playerStat.weapons[WEAPON_TYPE_C4].bulletsFired),
			#("sw24",	playerStat.weapons[WEAPON_TYPE_CLAYMORE].bulletsFired),
			#("sw25",	playerStat.weapons[WEAPON_TYPE_RIFLE_ROCKET].bulletsFired),
			#("sw26",	playerStat.weapons[WEAPON_TYPE_SENTRY_GUN].bulletsFired),
			#("sw27",	playerStat.weapons[WEAPON_TYPE_SENTRY_DRONE].bulletsFired),
			#("sw28",	playerStat.weapons[WEAPON_TYPE_GROUND_CANNON].bulletsFired),
			#("sw29",	playerStat.weapons[WEAPON_TYPE_TITAN_CANNON].bulletsFired),
			#("sw30",	playerStat.weapons[WEAPON_TYPE_VEHICLE_AA].bulletsFired),
			#("sw31",	playerStat.weapons[WEAPON_TYPE_EXPLOSIVE_ROUNDS_SHOTGUN].bulletsFired),

			#("se0",		playerStat.weapons[WEAPON_TYPE_SHOCKPADDLES].bulletsFired),
			#("se1",	playerStat.weapons[WEAPON_TYPE_WRENCH].bulletsFired),
			#("se2",		playerStat.weapons[WEAPON_TYPE_MEDIC_PACK].bulletsFired),
			#("se3",	playerStat.weapons[WEAPON_TYPE_CAMOUFLAGE].bulletsFired),
			#("se4",		playerStat.weapons[WEAPON_TYPE_FLIPPER_MINE].bulletsFired),
			#("se5",		playerStat.weapons[WEAPON_TYPE_MEDIC_HUB].bulletsFired),
			#("se6",		playerStat.weapons[WEAPON_TYPE_AMMO_HUB].bulletsFired),
			#("se7",		playerStat.weapons[WEAPON_TYPE_BEACON].bulletsFired),
			#("se8",		playerStat.weapons[WEAPON_TYPE_SONAR].bulletsFired),
			#("se9",		playerStat.weapons[WEAPON_TYPE_RECON_DRONE].bulletsFired),
			#("se10",	playerStat.weapons[WEAPON_TYPE_EMP_GRENADE].bulletsFired),
			#("se11",	playerStat.weapons[WEAPON_TYPE_EMP_MINE].bulletsFired),
			#("se12",	playerStat.weapons[WEAPON_TYPE_DECOY].bulletsFired),
			#("se13",	playerStat.weapons[WEAPON_TYPE_THROW_MEDPACK].bulletsFired),
			#("se14",	playerStat.weapons[WEAPON_TYPE_MINE_BAIT].bulletsFired),
			#("se15",	playerStat.weapons[WEAPON_TYPE_INFANTRY_SONAR].bulletsFired),
		
			#("hw0",		playerStat.weapons[WEAPON_TYPE_PAC_SNIPER].bulletsHit),
			#("hw1",		playerStat.weapons[WEAPON_TYPE_PAC_AR].bulletsHit),
			#("hw2",		playerStat.weapons[WEAPON_TYPE_PAC_AV].bulletsHit),
			#("hw3",		playerStat.weapons[WEAPON_TYPE_PAC_SMG].bulletsHit),
			#("hw4",		playerStat.weapons[WEAPON_TYPE_PAC_LMG].bulletsHit),
			#("hw5",		playerStat.weapons[WEAPON_TYPE_PAC_PISTOL].bulletsHit),
			#("hw6",		playerStat.weapons[WEAPON_TYPE_EU_SNIPER].bulletsHit),
			#("hw7",		playerStat.weapons[WEAPON_TYPE_EU_AR].bulletsHit),
			#("hw8",		playerStat.weapons[WEAPON_TYPE_EU_AV].bulletsHit),
			#("hw9",		playerStat.weapons[WEAPON_TYPE_EU_SMG].bulletsHit),
			#("hw10",	playerStat.weapons[WEAPON_TYPE_EU_LMG].bulletsHit),
			#("hw11",	playerStat.weapons[WEAPON_TYPE_EU_PISTOL].bulletsHit),
			#("hw12",	playerStat.weapons[WEAPON_TYPE_KNIFE].bulletsHit),
			#("hw13",	playerStat.weapons[WEAPON_TYPE_CARBINE].bulletsHit),
			#("hw14",	playerStat.weapons[WEAPON_TYPE_ADV_SNIPER].bulletsHit),
			#("hw15",	playerStat.weapons[WEAPON_TYPE_HEAVY_AR].bulletsHit),			
			#("hw16",	playerStat.weapons[WEAPON_TYPE_LIGHT_AR].bulletsHit),			
			#("hw17",	playerStat.weapons[WEAPON_TYPE_HEAVY_AV].bulletsHit),			
			#("hw18",	playerStat.weapons[WEAPON_TYPE_UNLOCK_SMG].bulletsHit),
			#("hw19",	playerStat.weapons[WEAPON_TYPE_UNLOCK_LMG].bulletsHit),
			#("hw20",	playerStat.weapons[WEAPON_TYPE_AUTO_SHOTGUN].bulletsHit),
			#("hw21",	playerStat.weapons[WEAPON_TYPE_MINE].bulletsHit),
			#("hw22",	playerStat.weapons[WEAPON_TYPE_GRENADE].bulletsHit),
			#("hw23",	playerStat.weapons[WEAPON_TYPE_C4].bulletsHit),
			#("hw24",	playerStat.weapons[WEAPON_TYPE_CLAYMORE].bulletsHit),
			#("hw25",	playerStat.weapons[WEAPON_TYPE_RIFLE_ROCKET].bulletsHit),
			#("hw26",	playerStat.weapons[WEAPON_TYPE_SENTRY_GUN].bulletsHit),
			#("hw27",	playerStat.weapons[WEAPON_TYPE_SENTRY_DRONE].bulletsHit),
			#("hw28",	playerStat.weapons[WEAPON_TYPE_GROUND_CANNON].bulletsHit),
			#("hw29",	playerStat.weapons[WEAPON_TYPE_TITAN_CANNON].bulletsHit),
			#("hw30",	playerStat.weapons[WEAPON_TYPE_VEHICLE_AA].bulletsHit),
			#("hw31",	playerStat.weapons[WEAPON_TYPE_EXPLOSIVE_ROUNDS_SHOTGUN].bulletsHit),

			#("he0",		playerStat.weapons[WEAPON_TYPE_SHOCKPADDLES].bulletsHit),
			#("he1",	playerStat.weapons[WEAPON_TYPE_WRENCH].bulletsHit),
			#("he2",	playerStat.weapons[WEAPON_TYPE_MEDIC_PACK].bulletsHit),
			#("he3",	playerStat.weapons[WEAPON_TYPE_CAMOUFLAGE].bulletsHit),
			#("he4",	playerStat.weapons[WEAPON_TYPE_FLIPPER_MINE].bulletsHit),
			#("he5",	playerStat.weapons[WEAPON_TYPE_MEDIC_HUB].bulletsHit),
			#("he6",	playerStat.weapons[WEAPON_TYPE_AMMO_HUB].bulletsHit),
			#("he7",	playerStat.weapons[WEAPON_TYPE_BEACON].bulletsHit),
			#("he8",	playerStat.weapons[WEAPON_TYPE_SONAR].bulletsHit),
			#("he9",		playerStat.weapons[WEAPON_TYPE_RECON_DRONE].bulletsHit),
			#("he10",	playerStat.weapons[WEAPON_TYPE_EMP_GRENADE].bulletsHit),
			#("he11",	playerStat.weapons[WEAPON_TYPE_EMP_MINE].bulletsHit),
			#("he12",	playerStat.weapons[WEAPON_TYPE_DECOY].bulletsHit),
			#("he13",	playerStat.weapons[WEAPON_TYPE_THROW_MEDPACK].bulletsHit),
			#("he14",	playerStat.weapons[WEAPON_TYPE_MINE_BAIT].bulletsHit),
			#("he15",	playerStat.weapons[WEAPON_TYPE_INFANTRY_SONAR].bulletsHit),
				
			]

	weapkeyvals = []
	for k in weaponKeys:
		if k[1] == 0: 
			continue
		weapkeyvals.append ("\\".join((k[0], str(k[1]))))

	weaponSnapShot = "\\".join(weapkeyvals)
	
	allSnapShots = []
	if len(playerSnapShot) > 0: allSnapShots = allSnapShots + [playerSnapShot]
	if len(medalsSnapShot) > 0: allSnapShots = allSnapShots + [medalsSnapShot]
	if len(vehicleSnapShot) > 0: allSnapShots = allSnapShots + [vehicleSnapShot]
	if len(kitSnapShot) > 0: allSnapShots = allSnapShots + [kitSnapShot]
	if len(weaponSnapShot) > 0: allSnapShots = allSnapShots + [weaponSnapShot]
	
	playerSnapShot = "\\".join(allSnapShots)
	
	
	# add pid to all keys (gamespy likes this)
	transformedSnapShot = ""
	i = 0
	idString = "_" + str(playerIndex)
	
	while i < len(playerSnapShot):
		key = ""
		while playerSnapShot[i] != "\\":
			key += playerSnapShot[i]
			i += 1
		i += 1
		value = ""
		while i < len(playerSnapShot) and playerSnapShot[i] != "\\":
			value += playerSnapShot[i]
			i += 1

		transformedKeyVal = key + idString + "\\" + value
		if i != len(playerSnapShot):
			transformedKeyVal += "\\"
			
		transformedSnapShot += transformedKeyVal
		i += 1
	
	return "\\" + transformedSnapShot

def accPlayerGlobalStats(player):	
	if player.stats.score < 0: player.stats.score = 0
	if player.stats.cmdScore < 0: player.stats.cmdScore = 0
	if player.stats.teamScore < 0: player.stats.teamScore = 0
	if player.stats.skillScore < 0: player.stats.skillScore = 0
	if player.score.experienceScore < 0: player.score.experienceScore = 0
	if player.score.awayBonusScore < 0: player.score.awayBonusScore = 0
	if player.score.experienceScoreIAR < 0: player.score.experienceScoreIAR = 0
	if player.score.awayBonusScoreIAR < 0: player.score.awayBonusScoreIAR = 0

	if  "tkls" in player.medals.globalKeys:
		player.medals.globalKeys["tkls"] += player.stats.teamkills

	if  "tdmg" in player.medals.globalKeys:
		player.medals.globalKeys["tdmg"] += player.stats.teamDamages

	if  "tvdmg" in player.medals.globalKeys:
		player.medals.globalKeys["tdmg"] += player.stats.teamVehicleDamages

	if  "dveh" in player.medals.globalKeys:
		player.medals.globalKeys["tdmg"] += player.stats.disabledVehicles

	if 'gsco' in player.medals.globalKeys:
		player.medals.globalKeys['gsco'] += player.stats.score - player.score.diffRankScore

	if 'expts' in player.medals.globalKeys:
		player.medals.globalKeys['expts'] += player.score.experienceScore

	if 'bnspt' in player.medals.globalKeys:
		player.medals.globalKeys['bnspt'] += int(player.score.awayBonusScore)

	if 'crpt' in player.medals.globalKeys:
		player.medals.globalKeys['crpt'] += (player.stats.score - player.score.diffRankScore)  + player.score.experienceScore + int(player.score.awayBonusScore)

	if 'tt' in player.medals.globalKeys:
		player.medals.globalKeys['tt'] += player.stats.timePlayed

	if 'twsc' in player.medals.globalKeys:
		player.medals.globalKeys['twsc'] += player.stats.teamScore

	if 'ss' in player.medals.globalKeys:
		player.medals.globalKeys['ss'] += player.stats.skillScore

	if 'cpt' in player.medals.globalKeys:
		player.medals.globalKeys['cpt'] += player.score.cpCaptures + player.score.cpNeutralizes

	if 'capa' in player.medals.globalKeys:
		player.medals.globalKeys['capa'] += player.score.cpAssists + player.score.cpNeutralizeAssists

	if 'suic' in player.medals.globalKeys:
		player.medals.globalKeys['suic'] += player.score.suicides

	if 'dcpt' in player.medals.globalKeys:
		player.medals.globalKeys['dcpt'] += player.score.cpDefends

	if 'hls' in player.medals.globalKeys:
		player.medals.globalKeys['hls'] += player.score.heals

	if 'rvs' in player.medals.globalKeys:
		player.medals.globalKeys['rvs'] += player.score.revives

	if 'rps' in player.medals.globalKeys:
		player.medals.globalKeys['rps'] += player.score.repairs

	if 'resp' in player.medals.globalKeys:
		player.medals.globalKeys['resp'] += player.score.ammos

	if 'dass' in player.medals.globalKeys:
		player.medals.globalKeys['dass'] += player.stats.driverSpecials + player.stats.driverAssists

	if 'md' in player.medals.globalKeys:
		player.medals.globalKeys['md'] += player.score.missilesDestroyed

	if 'tgr' in player.medals.globalKeys:
		player.medals.globalKeys['tgr'] += player.stats.titanWeaponsRepaired

	if 'tgd' in player.medals.globalKeys:
		player.medals.globalKeys['tgd'] += player.stats.titanWeaponsDestroyed

	if 'tdrps' in player.medals.globalKeys:
		player.medals.globalKeys['bnspt'] += player.stats.titanDrops

	if 'tas' in player.medals.globalKeys:
		player.medals.globalKeys['tas'] += player.stats.titanAttackKills

	if 'tds' in player.medals.globalKeys:
		player.medals.globalKeys['tds'] += player.stats.titanDefendKills

	if 'tcd' in player.medals.globalKeys:
		player.medals.globalKeys['tcd'] += player.score.titanPartsDestroyed

	if 'tcrd' in player.medals.globalKeys:
		player.medals.globalKeys['tcrd'] += player.score.titanCoreDestroyed

	if 'tcr' in player.medals.globalKeys:
		player.medals.globalKeys['tcr'] += player.score.titanCoreRepaired
	
	if 'td' in player.medals.globalKeys:
		player.medals.globalKeys['td'] += player.score.titanDamage

	if 'ddgc' in player.medals.globalKeys:
		player.medals.globalKeys['ddgc'] += player.score.groundCannonsDestroyed

	if 'rpgc' in player.medals.globalKeys:
		player.medals.globalKeys['rpgc'] += player.score.groundCannonsRepaired

	if 'slbspn' in player.medals.globalKeys:
		player.medals.globalKeys['slbspn'] += player.score.squadLeaderBeaconSpawns

	if 'sluav' in player.medals.globalKeys:
		player.medals.globalKeys['sluav'] += player.stats.squadLeaderUAV

	if 'slpts' in player.medals.globalKeys:
		player.medals.globalKeys['slpts'] += player.score.squadLeaderBonusScore

	if 'cs' in player.medals.globalKeys:
		player.medals.globalKeys['cs'] += player.stats.cmdScore

	if 'tac' in player.medals.globalKeys:
		player.medals.globalKeys['tac'] += player.stats.timeAsCmd

	if 'tasm' in player.medals.globalKeys:
		player.medals.globalKeys['tasm'] += player.stats.timeInSquad- player.stats.timeAsSql

	if 'salw' in player.medals.globalKeys:
		player.medals.globalKeys['salw'] += player.stats.timePlayed - (player.stats.timeInSquad + player.stats.timeAsSql + player.stats.timeAsCm)

	if 'tasl' in player.medals.globalKeys:
		player.medals.globalKeys['tasl'] +=  player.stats.timeAsSql

	if 'awybt' in player.medals.globalKeys:
		player.medals.globalKeys['awybt'] -= player.stats.timePlayed
		player.stats.awayBonusTimeLeft = player.medals.globalKeys['awybt']

		if player.stats.awayBonusTimeLeft < 0:
			player.stats.awayBonusTimeLeft = 0
		if player.medals.globalKeys['awybt'] < 0:
			player.medals.globalKeys['awybt'] = 0

	#Vehicles
	i = 0
	while i < NUM_VEHICLE_TYPES:
		key = "vtp-" + str(i)

		if key in player.medals.globalKeys:
			player.medals.globalKeys[key] += player.stats.vehicles[i].timeInObject

		key = "vkls-" + str(i)

		if key in player.medals.globalKeys:
			player.medals.globalKeys[key] += player.stats.vehicles[i].kills

		key = "vrkls-" + str(i)

		if  key in player.medals.globalKeys:
			player.medals.globalKeys[key] += player.stats.vehicles[i].roadKills


		key = "vdstry-" + str(i)

		if key in player.medals.globalKeys:
			player.medals.globalKeys[key] += player.stats.vehicles[i].destroyed

		i += 1

	#Kits	
	i = 0
	while i < NUM_KIT_TYPES:
		key = "ktt-" + str(i)

		if key in player.medals.globalKeys:
			player.medals.globalKeys[key] += player.stats.kits[i].timeInObject

		key = "kkls-" + str(i)

		if  key in player.medals.globalKeys:
			player.medals.globalKeys[key] += player.stats.kits[i].kills

		i += 1

	#Weapons
	i = 0
	while i < WEAPON_TYPE_EQUIPMENT_START:
		key = "wtp-" + str(i)

		if key in player.medals.globalKeys:
			player.medals.globalKeys[key] += player.stats.weapons[i].timeInObject

		#key = "wtpk-" + str(i)

		#if key in player.medals.globalKeys:
		#	player.medals.globalKeys[key] += player.stats.weapons[i].timeInKit

		key = "wkls-" + str(i)

		if key in player.medals.globalKeys:
			player.medals.globalKeys[key] += player.stats.weapons[i].kills

		key = "wdths-" + str(i)

		if key in player.medals.globalKeys:
			player.medals.globalKeys[key] += player.stats.weapons[i].killedBy

		#key = "wshts-" + str(i)

		#if key in player.medals.globalKeys:
		#	player.medals.globalKeys[key] += player.stats.weapons[i].bulletsFired


		#key = "whts-" + str(i)

		#if key in player.medals.globalKeys:
		#	player.medals.globalKeys[key] += player.stats.weapons[i].bulletsHit

		i += 1

	#Equipment
	i = WEAPON_TYPE_EQUIPMENT_START
	while i < NUM_WEAPON_TYPES:
		key = "etp-" + str(i)

		if  key in player.medals.globalKeys:
			player.medals.globalKeys[key] += player.stats.weapons[i].timeInObject

		#key = "etpk-" + str(i)

		#if  key in player.medals.globalKeys:
		#	player.medals.globalKeys[key] += player.stats.weapons[i].timeInKit

		key = "ekls-" + str(i)

		if  key in player.medals.globalKeys:
			player.medals.globalKeys[key] += player.stats.weapons[i].kills

		key = "edths-" + str(i)

		if  key in player.medals.globalKeys:
			player.medals.globalKeys[key] += player.stats.weapons[i].killedBy

		#key = "eshts-" + str(i)

		#if  key in player.medals.globalKeys:
		#	player.medals.globalKeys[key] += player.stats.weapons[i].bulletsFired

		#key = "ehts-" + str(i)

		#if  key in player.medals.globalKeys:
		#	player.medals.globalKeys[key] += player.stats.weapons[i].bulletsHit

		key = "dse-" + str(i)

		if key in player.medals.globalKeys:
			player.medals.globalKeys[key] += player.stats.weapons[i].disabledBy

		i += 1
