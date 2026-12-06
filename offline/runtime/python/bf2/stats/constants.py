# stats keys

import host
import string
from bf2 import g_debug


# This constant value are defined in GametTypes.h
VT_INVALID				= 0
VT_FIGHTER				= 1
VT_PARACHUTE			= 2
VT_HELICOPTERATTACK		= 3
VT_HELICOPTERTRANSPORT	= 4
VT_RADAR				= 5
VT_UAV_TRAILER			= 6
VT_AA					= 7
VT_AAGUN				= 8
VT_APC					= 9
VT_ARTILLERY			= 10
VT_ATGUN				= 11
VT_HEAVYTANK			= 12
VT_SCOUTCAR				= 13
VT_STATIONARYMG			= 14
VT_SOLDIER				= 15
VT_BOAT					= 16


VEHICLE_TYPE_ARMOR 	= 0
VEHICLE_TYPE_AVIATOR	= 1
VEHICLE_TYPE_AIRDEFENSE	= 2
VEHICLE_TYPE_HELICOPTER	= 3
VEHICLE_TYPE_TRANSPORT	= 4
VEHICLE_TYPE_ARTILLERY	= 5
VEHICLE_TYPE_GRNDDEFENSE= 6
VEHICLE_TYPE_PARACHUTE	= 9
VEHICLE_TYPE_SOLDIER	= 10


NUM_VEHICLE_TYPES 		= 11
NUM_VEHICLE_ID_BEGIN	= 100
NUM_VEHICLE				= 53
VEHICLE_TYPE_UNKNOWN 	= NUM_VEHICLE_TYPES
VEHICLE_ID_UNKNOWN		= NUM_VEHICLE_ID_BEGIN + NUM_VEHICLE

WEAPON_TYPE_ASSAULT 	= 0
WEAPON_TYPE_ASSAULTGRN	= 1
WEAPON_TYPE_CARBINE	= 2
WEAPON_TYPE_LMG		= 3
WEAPON_TYPE_SNIPER	= 4
WEAPON_TYPE_PISTOL	= 5
WEAPON_TYPE_ATAA	= 6
WEAPON_TYPE_SMG		= 7
WEAPON_TYPE_SHOTGUN	= 8

WEAPON_TYPE_KNIFE	= 10
WEAPON_TYPE_C4		= 11
WEAPON_TYPE_CLAYMORE	= 12
WEAPON_TYPE_HANDGRENADE = 13
WEAPON_TYPE_SHOCKPAD	= 14
WEAPON_TYPE_ATMINE	= 15
WEAPON_TYPE_TARGETING	= 16

NUM_WEAPON_TYPES 	= 17
NUM_WEAPON_ID_BEGIN	= 100
NUM_WEAPON 			= 51

WEAPON_TYPE_UNKNOWN	= NUM_WEAPON_TYPES
WEAPON_ID_UNKNOWN 	= NUM_WEAPON_ID_BEGIN + NUM_WEAPON


KIT_TYPE_ASSAULT	= 0
KIT_TYPE_MEDIC		= 1
KIT_TYPE_ENGINEER	= 2
KIT_TYPE_AT			= 3
KIT_TYPE_SNIPER 	= 4
KIT_TYPE_SPECOPS	= 5
KIT_TYPE_SUPPORT 	= 6
NUM_KIT_TYPES		= 7
KIT_TYPE_UNKNOWN	= NUM_KIT_TYPES


ARMY_MEC		= 0
ARMY_USA		= 1
NUM_ARMIES		= 2
ARMY_UNKNOWN	= NUM_ARMIES


vehicleTypeMap = {
	"usapc_lav25"		: { 'type' : VEHICLE_TYPE_ARMOR, 'value' : 1 } ,
	"apc_btr90"			: { 'type' : VEHICLE_TYPE_ARMOR, 'value' : 2 } ,
	"apc_wz551"			: { 'type' : VEHICLE_TYPE_ARMOR, 'value' : 3 } ,
	"ustnk_m1a2"		: { 'type' : VEHICLE_TYPE_ARMOR, 'value' : 4 } ,
	"rutnk_t90"			: { 'type' : VEHICLE_TYPE_ARMOR, 'value' : 5 } ,
	"tnk_type98"		: { 'type' : VEHICLE_TYPE_ARMOR, 'value' : 6 } ,
	"usair_f18"			: { 'type' : VEHICLE_TYPE_AVIATOR, 'value' : 7 } ,
	"ruair_mig29"		: { 'type' : VEHICLE_TYPE_AVIATOR, 'value' : 8 } ,
	"air_j10"			: { 'type' : VEHICLE_TYPE_AVIATOR, 'value' : 9 } ,
	"usair_f15"			: { 'type' : VEHICLE_TYPE_AVIATOR, 'value' : 10 } ,
	"ruair_su34"		: { 'type' : VEHICLE_TYPE_AVIATOR, 'value' : 11 } ,
	"air_su30mkk"		: { 'type' : VEHICLE_TYPE_AVIATOR, 'value' : 12 } ,
	"air_f35b"			: { 'type' : VEHICLE_TYPE_AVIATOR, 'value' : 13 } ,
	"usaav_m6"			: { 'type' : VEHICLE_TYPE_AIRDEFENSE, 'value' : 14 } ,
	"aav_tunguska"		: { 'type' : VEHICLE_TYPE_AIRDEFENSE, 'value' : 15 } ,
	"aav_type95"		: { 'type' : VEHICLE_TYPE_AIRDEFENSE, 'value' : 16 } ,
	"usaas_stinger"		: { 'type' : VEHICLE_TYPE_AIRDEFENSE, 'value' : 17 } ,
	"igla_djigit"		: { 'type' : VEHICLE_TYPE_AIRDEFENSE, 'value' : 18 } ,
	"wasp_defence_front": { 'type' : VEHICLE_TYPE_AIRDEFENSE, 'value' : 19 } ,
	"wasp_defence_back"	: { 'type' : VEHICLE_TYPE_AIRDEFENSE, 'value' : 20 } ,
	"usthe_uh60"		: { 'type' : VEHICLE_TYPE_HELICOPTER, 'value' : 21 } ,
	"the_mi17"			: { 'type' : VEHICLE_TYPE_HELICOPTER, 'value' : 22 } ,
	"chthe_z8"			: { 'type' : VEHICLE_TYPE_HELICOPTER, 'value' : 23 } ,
	"ahe_ah1z"			: { 'type' : VEHICLE_TYPE_HELICOPTER, 'value' : 24 } ,
	"ahe_havoc"			: { 'type' : VEHICLE_TYPE_HELICOPTER, 'value' : 25 } ,
	"ahe_z10"			: { 'type' : VEHICLE_TYPE_HELICOPTER, 'value' : 26 } ,
	"jeep_faav"			: { 'type' : VEHICLE_TYPE_TRANSPORT, 'value' : 27 } ,
	"usjep_hmmwv"		: { 'type' : VEHICLE_TYPE_TRANSPORT, 'value' : 28 } ,
	"jep_paratrooper"	: { 'type' : VEHICLE_TYPE_TRANSPORT, 'value' : 29 } ,
	"jep_mec_paratrooper"	: { 'type' : VEHICLE_TYPE_TRANSPORT, 'value' : 30 } ,
	"jep_vodnik"		: { 'type' : VEHICLE_TYPE_TRANSPORT, 'value' : 31 } ,
	"jep_nanjing"		: { 'type' : VEHICLE_TYPE_TRANSPORT, 'value' : 32 } ,
	"uslcr_lcac"		: { 'type' : VEHICLE_TYPE_TRANSPORT, 'value' : 33 } ,
	"boat_rib"			: { 'type' : VEHICLE_TYPE_TRANSPORT, 'value' : 34 } ,
	"usart_lw155"		: { 'type' : VEHICLE_TYPE_ARTILLERY, 'value' : 35 } ,
	"ars_d30"			: { 'type' : VEHICLE_TYPE_ARTILLERY, 'value' : 36 } ,
	"ats_tow"			: { 'type' : VEHICLE_TYPE_GRNDDEFENSE, 'value' : 37 } ,
	"ats_hj8"			: { 'type' : VEHICLE_TYPE_GRNDDEFENSE, 'value' : 38 } ,
	"hmg_m2hb"			: { 'type' : VEHICLE_TYPE_GRNDDEFENSE, 'value' : 39 } ,
	"chhmg_kord"		: { 'type' : VEHICLE_TYPE_GRNDDEFENSE, 'value' : 40 } ,
	"mec_bipod"			: { 'type' : VEHICLE_TYPE_GRNDDEFENSE, 'value' : 41 } ,
	"us_bipod"			: { 'type' : VEHICLE_TYPE_GRNDDEFENSE, 'value' : 42 } ,
	"ch_bipod"			: { 'type' : VEHICLE_TYPE_GRNDDEFENSE, 'value' : 43 } ,
	"she_littlebird"	: { 'type' : VEHICLE_TYPE_HELICOPTER, 'value' : 44 } ,  
	"chhmg_type85"		: { 'type' : VEHICLE_TYPE_GRNDDEFENSE, 'value' : 45 } ,
	"chlmg_type95_stationary" : { 'type' : VEHICLE_TYPE_GRNDDEFENSE, 'value' : 46 } ,
	"hmg_m2hb_ammobox"	: { 'type' : VEHICLE_TYPE_GRNDDEFENSE, 'value' : 47 } ,
	"hmg_m134"			: { 'type' : VEHICLE_TYPE_GRNDDEFENSE, 'value' : 48 } ,
	"aas_phalanx"		: { 'type' : VEHICLE_TYPE_GRNDDEFENSE, 'value' : 49 } ,
	"rulmg_rpk74_stationary" : { 'type' : VEHICLE_TYPE_GRNDDEFENSE, 'value' : 50 } ,
	"uslmg_m249saw_stationary" : { 'type' : VEHICLE_TYPE_GRNDDEFENSE, 'value' : 51 } ,
	"aas_seasparrow"	: { 'type' : VEHICLE_TYPE_GRNDDEFENSE, 'value' : 52 } ,
	"us_soldier"		: { 'type' : VEHICLE_TYPE_SOLDIER, 'value' : 0 } ,
	"us_heavy_soldier"	: { 'type' : VEHICLE_TYPE_SOLDIER, 'value' : 0 } ,
	"us_light_soldier"	: { 'type' : VEHICLE_TYPE_SOLDIER, 'value' : 0 } ,
	"mec_soldier"		: { 'type' : VEHICLE_TYPE_SOLDIER, 'value' : 0 } ,
	"mec_light_soldier"	: { 'type' : VEHICLE_TYPE_SOLDIER, 'value' : 0 } ,
	"mec_heavy_soldier"	: { 'type' : VEHICLE_TYPE_SOLDIER, 'value' : 0 } ,
	"ch_soldier"		: { 'type' : VEHICLE_TYPE_SOLDIER, 'value' : 0 } ,
	"ch_light_soldier"	: { 'type' : VEHICLE_TYPE_SOLDIER, 'value' : 0 } ,
	"ch_heavy_soldier"	: { 'type' : VEHICLE_TYPE_SOLDIER, 'value' : 0 } ,
	"parachute"			: { 'type' : VEHICLE_TYPE_PARACHUTE, 'value' : 0  } ,
}

for v in vehicleTypeMap.itervalues():
	v['value'] = v['value'] + NUM_VEHICLE_ID_BEGIN

weaponTypeMap = {
	"usrif_m16a2"		: { 'type' : WEAPON_TYPE_ASSAULT, 'value' : 1 } ,
	"rurif_ak101"		: { 'type' : WEAPON_TYPE_ASSAULT, 'value' : 2 } ,
	"rurif_ak47"		: { 'type' : WEAPON_TYPE_ASSAULT, 'value' : 3 } ,
	"usrif_sa80"		: { 'type' : WEAPON_TYPE_ASSAULT, 'value' : 4 } ,
	"usrif_g3a3"		: { 'type' : WEAPON_TYPE_ASSAULT, 'value' : 5 } ,
	"usrif_m203"		: { 'type' : WEAPON_TYPE_ASSAULT, 'value' : 6 } ,
	"rurif_gp30"		: { 'type' : WEAPON_TYPE_ASSAULT, 'value' : 7 } ,
	"rurif_gp25"		: { 'type' : WEAPON_TYPE_ASSAULT, 'value' : 8 } ,
	"usrgl_m203"		: { 'type' : WEAPON_TYPE_ASSAULTGRN, 'value' : 9 } ,
	"rurgl_gp30"		: { 'type' : WEAPON_TYPE_ASSAULTGRN, 'value' : 10 } ,
	"rurgl_gp25"		: { 'type' : WEAPON_TYPE_ASSAULTGRN, 'value' : 11 } ,
	"rurrif_ak74u"		: { 'type' : WEAPON_TYPE_CARBINE, 'value' : 12 } ,
	"usrif_m4"			: { 'type' : WEAPON_TYPE_CARBINE, 'value' : 13 } ,
	"rurif_ak74u"		: { 'type' : WEAPON_TYPE_CARBINE, 'value' : 14 } ,
	"chrif_type95"		: { 'type' : WEAPON_TYPE_CARBINE, 'value' : 15 } ,
	"usrif_g36c"		: { 'type' : WEAPON_TYPE_CARBINE, 'value' : 16 } ,
	"uslmg_m249saw"		: { 'type' : WEAPON_TYPE_LMG, 'value' : 17 } ,
	"rulmg_rpk74"		: { 'type' : WEAPON_TYPE_LMG, 'value' : 18 } ,
	"chlmg_type95"		: { 'type' : WEAPON_TYPE_LMG, 'value' : 19 } , 
	"rulmg_pkm"			: { 'type' : WEAPON_TYPE_LMG, 'value' : 20 } ,
	"usrif_m24"			: { 'type' : WEAPON_TYPE_SNIPER, 'value' : 21 } ,
	"rurif_dragunov"	: { 'type' : WEAPON_TYPE_SNIPER, 'value' : 22 } ,
	"chsni_type88"		: { 'type' : WEAPON_TYPE_SNIPER, 'value' : 23 } ,
	"ussni_m82a1"		: { 'type' : WEAPON_TYPE_SNIPER, 'value' : 24 } ,
	"ussni_m95_barret"	: { 'type' : WEAPON_TYPE_SNIPER, 'value' : 25 } ,
	"uspis_92fs"		: { 'type' : WEAPON_TYPE_PISTOL, 'value' : 26 } ,
	"uspis_92fs_silencer"	: { 'type' : WEAPON_TYPE_PISTOL, 'value' : 27 } ,
	"rupis_baghira"		: { 'type' : WEAPON_TYPE_PISTOL, 'value' : 28 } ,
	"rupis_baghira_silencer": { 'type' : WEAPON_TYPE_PISTOL, 'value' : 29 } ,
	"chpis_qsz92"		: { 'type' : WEAPON_TYPE_PISTOL, 'value' : 30 } ,
	"chpis_qsz92_silencer"	: { 'type' : WEAPON_TYPE_PISTOL, 'value' : 31 } ,
	"usatp_predator"	: { 'type' : WEAPON_TYPE_ATAA, 'value' : 32 } ,
	"chat_eryx"			: { 'type' : WEAPON_TYPE_ATAA, 'value' : 33 } ,
	"usrif_mp5_a3"		: { 'type' : WEAPON_TYPE_SMG, 'value' : 34 } ,
	"rurif_bizon"		: { 'type' : WEAPON_TYPE_SMG, 'value' : 35 } ,
	"chrif_type85"		: { 'type' : WEAPON_TYPE_SMG, 'value' : 36 } ,
	"usrif_remington11_87"	: { 'type' : WEAPON_TYPE_SHOTGUN, 'value' : 37 } ,
	"rusht_saiga12"		: { 'type' : WEAPON_TYPE_SHOTGUN, 'value' : 38 } ,
	"chsht_norinco982"	: { 'type' : WEAPON_TYPE_SHOTGUN, 'value' : 39 } ,
	"chsht_protecta"	: { 'type' : WEAPON_TYPE_SHOTGUN, 'value' : 40 } ,
	"ussht_jackhammer"	: { 'type' : WEAPON_TYPE_SHOTGUN, 'value' : 41 } ,
	"kni_knife"			: { 'type' : WEAPON_TYPE_KNIFE, 'value' : 42 } ,
	"c4_explosives"		: { 'type' : WEAPON_TYPE_C4, 'value' : 43 } ,
	"ushgr_m67"			: { 'type' : WEAPON_TYPE_HANDGRENADE, 'value' : 44 } ,
	"usmin_claymore"	: { 'type' : WEAPON_TYPE_CLAYMORE, 'value' : 45 } ,
	"defibrillator"		: { 'type' : WEAPON_TYPE_SHOCKPAD, 'value' : 46 } ,
	"at_mine"			: { 'type' : WEAPON_TYPE_ATMINE, 'value' : 47 } ,
	"simrad"			: { 'type' : WEAPON_TYPE_TARGETING, 'value' : 48 } ,
	"sasrif_g36k"		: { 'type' : WEAPON_TYPE_CARBINE, 'value' : 49 } ,
	"eurif_fnp90"		: { 'type' : WEAPON_TYPE_SMG, 'value' : 50 }
}

for w in weaponTypeMap.itervalues():
	w['value'] = w['value'] + NUM_WEAPON_ID_BEGIN

kitTypeMap = {
	"us_at"		: KIT_TYPE_AT,
	"us_assault"	: KIT_TYPE_ASSAULT,
	"us_engineer"	: KIT_TYPE_ENGINEER,
	"us_medic"	: KIT_TYPE_MEDIC,
	"us_specops"	: KIT_TYPE_SPECOPS,
	"us_support"	: KIT_TYPE_SUPPORT,
	"us_sniper"	: KIT_TYPE_SNIPER,
	"mec_at" 	: KIT_TYPE_AT,
	"mec_assault"	: KIT_TYPE_ASSAULT,
	"mec_engineer"	: KIT_TYPE_ENGINEER,
	"mec_medic"	: KIT_TYPE_MEDIC,
	"mec_specops"	: KIT_TYPE_SPECOPS,
	"mec_support"	: KIT_TYPE_SUPPORT,
	"mec_sniper"	: KIT_TYPE_SNIPER,
	"ch_at" 	: KIT_TYPE_AT,
	"ch_assault"	: KIT_TYPE_ASSAULT,
	"ch_engineer"	: KIT_TYPE_ENGINEER,
	"ch_medic"	: KIT_TYPE_MEDIC,
	"ch_specops"	: KIT_TYPE_SPECOPS,
	"ch_support"	: KIT_TYPE_SUPPORT,
	"ch_sniper"	: KIT_TYPE_SNIPER
}

armyMap = {
	"us"		: ARMY_USA,
	"mec"		: ARMY_MEC,
}

mapMap = {
	"kubra_dam"		: "0",
	"mashtuur_city"		: "1",
	"operation_clean_sweep" : "2",
	"zatar_wetlands"	: "3",
	"strike_at_karkand"	: "4",
	"sharqi_peninsula"	: "5",
	"gulf_of_oman"		: "6",
	"daqing_oilfields"	: "100",
	"dalian_plant"		: "101",
	"dragon_valley"		: "102",
	"fushe_pass"		: "103",
	"hingan_hills"		: "104",
	"songhua_stalemate"	: "105",
	"wake_island_2007"	: "601",
}
UNKNOWN_MAP = 99

gameModeMap = {
	"gpm_cq"		: 0,
	"gpm_sl"		: 1,
}
UNKNOWN_GAMEMODE = 99



def getVehicleType(templateName):
	try:
		vehicleType = vehicleTypeMap[string.lower(templateName)]
	except KeyError:
		return VEHICLE_TYPE_UNKNOWN
	
	return vehicleType['type']

def getVehicleID(templateName):
	try:
		vehicleType = vehicleTypeMap[string.lower(templateName)]
	except KeyError:
		return VEHICLE_ID_UNKNOWN
	
	return vehicleType['value']
	
def getWeaponType(templateName):
	try:
		weapon = weaponTypeMap[string.lower(templateName)]
	except KeyError:
		return WEAPON_TYPE_UNKNOWN
	
	return weapon['type']
	

def getWeaponID(templateName):
	try:
		weapon = weaponTypeMap[string.lower(templateName)]
	except KeyError:
		return WEAPON_ID_UNKNOWN
	
	return weapon['value']

	
def getKitType(templateName):	
	if 'CustomKit0' in templateName:
		kitType = KIT_TYPE_ASSAULT
	elif 'CustomKit1' in templateName:
		kitType = KIT_TYPE_MEDIC
	elif 'CustomKit2' in templateName:
		kitType = KIT_TYPE_ENGINEER
	elif 'CustomKit3' in templateName:
		kitType = KIT_TYPE_AT
	elif 'CustomKit4' in templateName:
		kitType = KIT_TYPE_SNIPER
	elif 'CustomKit5' in templateName:
		kitType = KIT_TYPE_SPECOPS
	elif 'CustomKit6' in templateName:
		kitType = KIT_TYPE_SUPPORT
	else:
		try:
			kitType = kitTypeMap[string.lower(templateName)]
		except KeyError:
			kitType = KIT_TYPE_UNKNOWN

	return kitType	
	
def getArmy(templateName):
	try:
		army = armyMap[string.lower(templateName)]
	except KeyError:
		return ARMY_UNKNOWN
	
	return army



def getMapId(mapName):
	try:
		mapId = mapMap[string.lower(mapName)]
	except KeyError:
		return UNKNOWN_MAP
	
	return mapId



def getGameModeId(gameMode):
	try:
		gameModeId = gameModeMap[string.lower(gameMode)]
	except KeyError:
		return UNKNOWN_GAMEMODE
	
	return gameModeId


if g_debug: print "Stat constants loaded"