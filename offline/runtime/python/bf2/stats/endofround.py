import host
import bf2.PlayerManager
import bf2.GameLogic
from constants import *
from bf2 import g_debug
from bf2.stats.stats import getStatsMap

#IGNORED_VEHICLES = [ VEHICLE_TYPE_ANTI_AIR, VEHICLE_TYPE_GDEF, VEHICLE_TYPE_PARACHUTE, VEHICLE_TYPE_SOLDIER ]
#SPECIAL_WEAPONS = { WEAPON_TYPE_EU_SNIPER : WEAPON_TYPE_PAC_SNIPER, WEAPON_TYPE_EU_AR : WEAPON_TYPE_PAC_AR, WEAPON_TYPE_EU_AV : WEAPON_TYPE_PAC_AV, WEAPON_TYPE_EU_SMG : WEAPON_TYPE_PAC_SMG, WEAPON_TYPE_EU_LMG : WEAPON_TYPE_PAC_LMG, WEAPON_TYPE_EU_PISTOL : WEAPON_TYPE_PAC_PISTOL, WEAPON_TYPE_EXPLOSIVE_ROUNDS_SHOTGUN : WEAPON_TYPE_EXPLOSIVE_ROUNDS_SHOTGUN }
#IGNORED_WEAPONS = [ WEAPON_TYPE_GROUND_CANNON, WEAPON_TYPE_TITAN_CANNON ] // Replaced with ignored weapon index
#IGNORED_WEAPON_INDEX = WEAPON_TYPE_GROUND_CANNON
#SPECIAL_VEHICLE = { VEHICLE_TYPE_TITAN_AA : VEHICLE_TYPE_TITAN, VEHICLE_TYPE_TITAN_GDEF : VEHICLE_TYPE_TITAN }

def init():
	if g_debug: print "End of round module initialized."

def invoke():
	if g_debug: print "Invoked end-of-round data-send"

	# collect needed stats
	e = {}
	
	statsMap = getStatsMap()
	sortedPlayers = []
#	ranked = host.ss_getParam('ranked')
#	if ranked:
#		e["r"] = ranked

	if g_debug: print "EOR: statsMap length: " + str( len(statsMap) )

	# find top player in different categories
	for sp in statsMap.itervalues():
		p = bf2.playerManager.getPlayerByIndex(sp.playerId)
		if p == None or p.isAIPlayer():
			continue
		
		player = sp.name
		e[player] = {}
		# vehicle 
		# - timeInObject
		# - roadKills
		# - kills
		for w in sp.weapons:
			
			if w < 0 or w >= WEAPON_ID_UNKNOWN:
				continue
			if w >= NUM_WEAPON_TYPES and w < NUM_WEAPON_ID_BEGIN:
				continue
				
			weapon = sp.weapons[w]
				
			if g_debug: print "weapon: " + str(w) + ", " + str(weapon.timeInObject)

			timeWithWeapon = int(weapon.timeInObject)
			if timeWithWeapon > 0 or weapon.kills > 0:
				e[player]["wsk" + str(weapon.type)] = weapon.kills
				#e[player]["wsa" + str(weapon.type)] = "%.3g" % weapon.accuracy
				e[player]["wst" + str(weapon.type)] = timeWithWeapon
				#e[player]["wsf" + str(weapon.type)] = weapon.bulletsFired
				#e[player]["wsh" + str(weapon.type)] = weapon.bulletsHit
				e[player]["wsd" + str(weapon.type)] = weapon.deaths
				e[player]["wss" + str(weapon.type)] = weapon.score
				
			
		for v in sp.vehicles:
			
			if v < 0 or v >= VEHICLE_ID_UNKNOWN:
				continue
			if v >= NUM_VEHICLE_TYPES and v < NUM_VEHICLE_ID_BEGIN:
				continue
				
			if v == VEHICLE_TYPE_SOLDIER or v == NUM_VEHICLE_ID_BEGIN:
				continue
				
				
			vehicle = sp.vehicles[v]

			if g_debug: print "vehicle: " + str(v) + ", " + str(vehicle.timeInObject)

			timeWithVehicle = int(vehicle.timeInObject)
			if timeWithVehicle > 0 or vehicle.kills > 0 or vehicle.roadKills > 0:
				e[player]["vsk" + str(vehicle.type)] = vehicle.kills
				e[player]["vsr" + str(vehicle.type)] = vehicle.roadKills
				e[player]["vst" + str(vehicle.type)] = timeWithVehicle
				e[player]["vss" + str(vehicle.type)] = vehicle.score
				e[player]["vsd" + str(vehicle.type)] = vehicle.deaths

		
		if sp.localScore.cpCaptures > 0:
			e[player]["cpc"] = sp.localScore.cpCaptures
		
		if sp.localScore.cpDefends > 0:
			e[player]["cpd"] = sp.localScore.cpDefends
			
		if sp.localScore.cpNeutralizes > 0:
			e[player]["cpn"] = sp.localScore.cpNeutralizes
			
		if sp.localScore.cpAssists > 0:
			e[player]["cps"] = sp.localScore.cpAssists
			
		if sp.localScore.cpNeutralizeAssists > 0:
			e[player]["cpe"] = sp.localScore.cpNeutralizeAssists
			
		if sp.localScore.heals > 0:
			e[player]["hes"] = sp.localScore.heals
			
		if sp.localScore.revives > 0:
			e[player]["rvs"] = sp.localScore.revives
			
		if sp.localScore.repairs > 0:
			e[player]["rps"] = sp.localScore.repairs
			
		if sp.localScore.ammos > 0:
			e[player]["ams"] = sp.localScore.ammos
		
		for k in range(0, NUM_KIT_TYPES):
			if g_debug: print "kit time: " + str(k) + ", " + str(sp.kits[k].timeInObject)
			
			kit = sp.kits[k]
			timeWithKit = int(kit.timeInObject)
			if timeWithKit > 0 or kit.score > 0:
				e[player]["kts" + str(k)] = kit.score
				e[player]["ktt" + str(k)] = timeWithKit
				e[player]["ktd" + str(k)] = kit.deaths
				e[player]["ktk" + str(k)] = kit.kills
				
	dataString = ""
	for p in e:
		playerDataString = p
		for k in e[p]:
			playerDataString = playerDataString + "\t" + k + "\t" + str(e[p][k])
			
		dataString = dataString + "\\" + playerDataString
	
	if g_debug: print dataString
	host.gl_sendEndOfRoundData(dataString)
	
		
def findTop(e, vkey, nkey, value, name):
	if not vkey in e or value > e[vkey]:
		e[vkey] = value
		e[nkey] = name
