from bf2.stats.constants import *

globalKeysNeeded = {}


# criteria functions

def player_score (player_attr, value=None):
	if value == None:
		def _player_score (player):
			return getattr (player.score, player_attr)
	else:
		def _player_score (player):
			return getattr (player.score, player_attr) >= value
	return _player_score


def player_stat (player_attr, value):
	def _player_stat (player):
		return getattr (player.stats, player_attr) >= value
	return _player_stat

def object_stat (object_type, item_attr, item_type, value=None):
	if value == None:
		def _object_stat (player):
			return getattr (getattr (player.stats, object_type)[item_type], item_attr)
	else:
		def _object_stat (player):
			return getattr (getattr (player.stats, object_type)[item_type], item_attr) >= value
	return _object_stat

def has_medal (id, level=1):
	def _has_medal (player):
#		if not (id in player.medals.roundMedals and player.medals.roundMedals[id] >= level):
#			print "Didnt have medal: ", id, " in ", player.medals.roundMedals
		return id in player.medals.roundMedals and player.medals.roundMedals[id] >= level
	return _has_medal

def times_awarded(id, player):
	if id in player.medals.roundMedals:
		#print "Found medal %s with level %d" % (id, player.medals.roundMedals[id])
		return player.medals.roundMedals[id] # TIMES awarded, not level
	else:
		return 0

def global_stat_multiple_times (stat_key, value, id):
	globalKeysNeeded[stat_key] = 1
	def _global_stat_multiple_times (player):
		new_time_value = (value * (times_awarded(id, player)+1))
		return stat_key in player.medals.globalKeys and player.medals.globalKeys[stat_key] >= new_time_value
	return _global_stat_multiple_times

def global_stat (stat_key, value=None):
	globalKeysNeeded[stat_key] = 1
	if value == None:
		def _global_stat (player):
			if stat_key in player.medals.globalKeys: return player.medals.globalKeys[stat_key]
			else: return 0
	else:
		def _global_stat (player):
			return stat_key in player.medals.globalKeys and player.medals.globalKeys[stat_key] >= value
	return _global_stat


def has_rank (rank):
	def _has_rank (player):
		#print "Testing player for rank ", rank
		return player.score.rank == rank
	return _has_rank
			
# logical functions

def f_and (*arg_list):
	def _f_and (player):
		res = True
		for f in arg_list:
			res = res and f(player)
		#	print f(player)
		return res
	return _f_and

def f_or (*arg_list):
	def _f_or (player):
		res = True
		for f in arg_list:
			res = res or f(player)
		return res
	return _f_or

def f_not (f):
	def _f_not (player):
		return not f(player)
	return _f_not

def f_plus(a, b, value=None):
	if value == None:
		def _f_plus (player):
			return a(player) + b(player)
	else:
		def _f_plus (player):
			return a(player) + b(player) >= value
	return _f_plus

def f_div(a, b, value=None):
	if value == None:
		def _f_div (player):
			denominator = b(player)
			if denominator == 0: return a(player)+1
			else: return a(player) / denominator
	else:
		def _f_div (player):
			denominator = b(player)
			
			if denominator == 0: 
				return a(player)+1
			else: 
				return a(player) / denominator >= value

	return _f_div



# medal definitions

medal_data = (


	#Badges - Infantry

		#Knife Combat Badge

			#Basic
			('1031406_1',	'kcb',	1, object_stat ('weapons', 'kills', WEAPON_TYPE_KNIFE, 7)),

			#Veteran
			('1031406_2',	'kcb',	1, f_and( 	has_medal ('1031406_1'),
												global_stat ('wkl-9', 50),
												object_stat ('weapons', 'kills', WEAPON_TYPE_KNIFE, 7))),

			#Expert	
			('1031406_3',	'kcb',	1, f_and( 	has_medal ('1031406_2'),
												global_stat ('wkl-9', 100),
												object_stat ('weapons', 'kills', WEAPON_TYPE_KNIFE, 18))),


		#Pistol Combat Badge

			#Basic
			('1031619_1', 'pcb',	1, object_stat ('weapons', 'kills', WEAPON_TYPE_PISTOL, 5)),

			#Veteran
			('1031619_2', 'pcb',	1, f_and( 	has_medal ('1031619_1'),
												global_stat ('wkl-5', 50),
												object_stat ('weapons', 'kills', WEAPON_TYPE_PISTOL, 7))),

			#Expert
			('1031619_3', 'pcb',	1, f_and( 	has_medal ('1031619_2'),
												global_stat ('wkl-5', 500),
												object_stat ('weapons', 'kills', WEAPON_TYPE_PISTOL, 18))),


		#Assault Combat Badge

			#Basic
			('1031119_1', 'Acb',	1, object_stat ('kits', 'kills', KIT_TYPE_ASSAULT, 5)),

			#Veteran
			('1031119_2', 'Acb',	1, f_and( 	has_medal ('1031119_1'),
												global_stat ('ktm-1', 54000),
												object_stat ('kits', 'kills', KIT_TYPE_ASSAULT, 20))),

			#Expert
			('1031119_3', 'Acb',	1, f_and( 	has_medal ('1031119_2'),
												global_stat ('ktm-1', 360000),
												object_stat ('kits', 'kills', KIT_TYPE_ASSAULT, 40))),


		#Anti-Tank Combat Badge

			#Basic
			('1031120_1', 'Atcb',	1, object_stat ('kits', 'kills', KIT_TYPE_AT, 10)),

			#Veteran
			('1031120_2', 'Atcb',	1, f_and( 	has_medal ('1031120_1'),
												global_stat ('ktm-0', 54000),
												object_stat ('kits', 'kills', KIT_TYPE_AT, 20))),

			#Expert
			('1031120_3', 'Atcb',	1, f_and( 	has_medal ('1031120_2'),
												global_stat ('ktm-0', 360000),
												object_stat ('kits', 'kills', KIT_TYPE_AT, 40))),


		#Sniper Combat Badge

			#Basic
			('1031109_1', 'Sncb',	1, object_stat ('kits', 'kills', KIT_TYPE_SNIPER, 10)),

			#Veteran
			('1031109_2', 'Sncb',	1, f_and( 	has_medal ('1031109_1'),
												global_stat ('ktm-6', 54000),
												object_stat ('kits', 'kills', KIT_TYPE_SNIPER, 15))),

			#Expert
			('1031109_3', 'Sncb',	1, f_and( 	has_medal ('1031109_2'),
												global_stat ('ktm-6', 360000),
												object_stat ('kits', 'kills', KIT_TYPE_SNIPER, 35))),

	
		#Spec Ops Combat Badge

			#Basic
			('1031115_1', 'Socb',	1, object_stat ('kits', 'kills', KIT_TYPE_SPECOPS, 5)),

			#Veteran
			('1031115_2', 'Socb',	1, f_and( 	has_medal ('1031115_1'),
												global_stat ('ktm-4', 54000),
												object_stat ('kits', 'kills', KIT_TYPE_SPECOPS, 20))),

			#Expert
			('1031115_3', 'Socb',	1, f_and( 	has_medal ('1031115_2'),
												global_stat ('ktm-4', 360000),
												object_stat ('kits', 'kills', KIT_TYPE_SPECOPS, 40))),


		#Support Combat Badge

			#Basic
			('1031121_1', 'Sucb',	1, object_stat ('kits', 'kills', KIT_TYPE_SUPPORT, 10)),

			#Veteran
			('1031121_2', 'Sucb',	1, f_and( 	has_medal ('1031121_1'),
												global_stat ('ktm-5', 54000),
												object_stat ('kits', 'kills', KIT_TYPE_SUPPORT, 20))),

			#Expert
			('1031121_3', 'Sucb',	1, f_and( 	has_medal ('1031121_2'),
												global_stat ('ktm-5', 360000),
												object_stat ('kits', 'kills', KIT_TYPE_SUPPORT, 40))),


		#Engineer Combat Badge

			#Basic
			('1031105_1', 'Ecb',	1, object_stat ('kits', 'kills', KIT_TYPE_ENGINEER, 10)),

			#Veteran
			('1031105_2', 'Ecb',	1, f_and( 	has_medal ('1031105_1'),
												global_stat ('ktm-2', 54000),
												object_stat ('kits', 'kills', KIT_TYPE_ENGINEER, 20))),

			#Expert
			('1031105_3', 'Ecb',	1, f_and( 	has_medal ('1031105_2'),
												global_stat ('ktm-2', 360000),
												object_stat ('kits', 'kills', KIT_TYPE_ENGINEER, 40))),


		#Medic Combat Badge

			#Basic
			('1031113_1', 'Mcb',	1, object_stat ('kits', 'kills', KIT_TYPE_MEDIC, 10)),

			#Veteran
			('1031113_2', 'Mcb',	1, f_and( 	has_medal ('1031113_1'),
												global_stat ('ktm-3', 54000),
												object_stat ('kits', 'kills', KIT_TYPE_MEDIC, 20))),

			#Expert
			('1031113_3', 'Mcb',	1, f_and( 	has_medal ('1031113_2'),
												global_stat ('ktm-3', 360000),
												object_stat ('kits', 'kills', KIT_TYPE_MEDIC, 40))),

		#Explosive Ordinance Badge

			#Basic
			('1032415_1', 'Eob',	1,	f_plus(	object_stat ('weapons', 'kills', WEAPON_TYPE_C4),
												f_plus(		object_stat ('weapons', 'kills', WEAPON_TYPE_ATMINE),
															object_stat ('weapons', 'kills', WEAPON_TYPE_CLAYMORE)), 13)),
												

			#Veteran
			('1032415_2', 'Eob',	1, f_and( 	has_medal ('1032415_1'),								
												global_stat ('wkl-11', 50),
												f_plus(	object_stat ('weapons', 'kills', WEAPON_TYPE_C4),
														f_plus(	object_stat ('weapons', 'kills', WEAPON_TYPE_ATMINE),
																object_stat ('weapons', 'kills', WEAPON_TYPE_CLAYMORE)), 23))),

			#Expert
			('1032415_3', 'Eob',	1, f_and( 	has_medal ('1032415_2'),
												global_stat ('wkl-11', 300),
												f_plus(	object_stat ('weapons', 'kills', WEAPON_TYPE_C4),
														f_plus(	object_stat ('weapons', 'kills', WEAPON_TYPE_ATMINE),
																object_stat ('weapons', 'kills', WEAPON_TYPE_CLAYMORE)), 37))),

		#First Aid Badge

			#Basic
			('1190601_1', 'Fab',	1, player_score ('heals', 5)),

			#Veteran
			('1190601_2', 'Fab',	1, f_and( 	has_medal ('1190601_1'),
												global_stat ('ktm-3', 54000),
												player_score ('heals', 10))),

			#Expert
			('1190601_3', 'Fab',	1, f_and( 	has_medal ('1190601_2'),
												global_stat ('heal', 750),
												global_stat ('ktm-3', 54000),
												player_score ('heals', 25))),


		#Engineer Badge

			#Basic
			('1190507_1', 'Eb',	1, player_score ('repairs', 5)),

			#Veteran
			('1190507_2', 'Eb',	1, f_and( 	has_medal ('1190507_1'),
											global_stat ('ktm-2', 54000),
											player_score ('repairs', 10))),

			#Expert
			('1190507_3', 'Eb',	0, f_and( 	has_medal ('1190507_2'),
											global_stat ('rpar', 250),
											global_stat ('ktm-2', 360000),
											player_score ('repairs', 25))),


		#Resupply Badge

			#Basic
			('1191819_1', 'Rb',	1, player_score ('ammos', 5)),

			#Veteran
			('1191819_2', 'Rb',	1, f_and( 	has_medal ('1191819_1'),
											global_stat ('ktm-5', 54000),
											player_score ('ammos', 10))),

			#Expert
			('1191819_3', 'Rb',	1, f_and( 	has_medal ('1191819_2'),
											global_stat ('rsup', 500),
											global_stat ('ktm-5', 360000),
											player_score ('ammos', 25))),


		#Command Badge

			#Basic
			('1190304_1', 'Cb',	1, player_score ('cmdScore', 40)),

			#Veteran
			('1190304_2', 'Cb',	1, f_and( 	has_medal ('1190304_1'),
											global_stat ('cdsc', 1000),
											player_stat ('timeAsCmd', 1500))),

			#Expert
			('1190304_3', 'Cb',	1, f_and( 	has_medal ('1190304_2'),
											global_stat ('cdsc', 10000),
											player_stat ('timeAsCmd', 1800))),



	#Badges - Vehicles

		#Armour Badge

			#Basic
			('1220118_1', 'Ab',	1, object_stat ('vehicles', 'rtime', VEHICLE_TYPE_ARMOR, 600)),

			#Veteran
			('1220118_2', 'Ab',	1, f_and( 	has_medal ('1220118_1'),
											global_stat ('vtm-0', 360000),
											object_stat ('vehicles', 'kills', VEHICLE_TYPE_ARMOR, 12))),

			#Expert
			('1220118_3', 'Ab',	1, f_and( 	has_medal ('1220118_2'),
											global_stat ('vtm-0', 1440000),
											object_stat ('vehicles', 'kills', VEHICLE_TYPE_ARMOR, 24))),


		#Transport Badge

			#Basic
			('1222016_1', 'Tb',	1, object_stat ('vehicles', 'rtime', VEHICLE_TYPE_TRANSPORT, 600)),

			#Veteran
			('1222016_2', 'Tb',	1, f_and( 	has_medal ('1222016_1'),
											global_stat ('vtm-4', 180000),
											global_stat ('dsab', 200),
											object_stat ('vehicles', 'roadKills', VEHICLE_TYPE_TRANSPORT, 5))),

			#Expert
			('1222016_3', 'Tb',	1, f_and( 	has_medal ('1222016_2'),
											global_stat ('vtm-4', 540000),
											global_stat ('dsab', 2000),
											object_stat ('vehicles', 'roadKills', VEHICLE_TYPE_TRANSPORT, 11))),


		#Helicopter Badge

			#Basic
			('1220803_1', 'Hb',	1, object_stat ('vehicles', 'rtime', VEHICLE_TYPE_HELICOPTER, 900)),

			#Veteran
			('1220803_2', 'Hb',	1, f_and( 	has_medal ('1220803_1'),
								global_stat ('vtm-3', 360000),
								object_stat ('vehicles', 'kills', VEHICLE_TYPE_HELICOPTER, 12))),

			#Expert
			('1220803_3', 'Hb',	1, f_and( 	has_medal ('1220803_2'),
								global_stat ('vtm-3', 1440000),
								object_stat ('vehicles', 'kills', VEHICLE_TYPE_HELICOPTER, 24))),


		#Aviator Badge

			#Basic
			('1220122_1', 'Avb',	1, object_stat ('vehicles', 'rtime', VEHICLE_TYPE_AVIATOR, 600)),

			#Veteran
			('1220122_2', 'Avb',	1, f_and( 	has_medal ('1220122_1'),
												global_stat ('vtm-1', 360000),
												object_stat ('vehicles', 'kills', VEHICLE_TYPE_AVIATOR, 12))),

			#Expert
			('1220122_3', 'Avb',	1, f_and( 	has_medal ('1220122_2'),
												global_stat ('vtm-1', 1080000),
												object_stat ('vehicles', 'kills', VEHICLE_TYPE_AVIATOR, 24))),


		#Air Defence Badge

			#Basic
			('1220104_1', 'adb',	1, object_stat ('vehicles', 'rtime', VEHICLE_TYPE_AIRDEFENSE, 600)),

			#Veteran
			('1220104_2', 'adb',	1, f_and( 	has_medal ('1220104_1'),
												global_stat ('vtm-2', 108000),
												object_stat ('vehicles', 'kills', VEHICLE_TYPE_AIRDEFENSE, 12))),

			#Expert
			('1220104_3', 'adb',	1, f_and( 	has_medal ('1220104_2'),
												global_stat ('vtm-2', 360000),
												object_stat ('vehicles', 'kills', VEHICLE_TYPE_AIRDEFENSE, 24))),


		#Ground Defence Badge

			#Basic
			('1031923_1', 'Swb',	1, object_stat ('vehicles', 'rtime', VEHICLE_TYPE_GRNDDEFENSE, 300)),

			#Veteran
			('1031923_2', 'Swb',	1, f_and( 	has_medal ('1031923_1'),
												global_stat ('vtm-6', 54000),
												object_stat ('vehicles', 'kills', VEHICLE_TYPE_GRNDDEFENSE, 12))),

			#Expert
			('1031923_3', 'Swb',	1, f_and( 	has_medal ('1031923_2'),
												global_stat ('vtm-6', 216000),
												object_stat ('vehicles', 'kills', VEHICLE_TYPE_GRNDDEFENSE, 24))),



		#Ribbons

		#####Mid-East Service  BACKEND ONLY
		#	(3191305,	'Msr',	0, f_and(


		#####Mid-East Service  BACKEND ONLY
		#	(3190605,	'Fsr',	0, f_and(


			#Combat Action Ribbon
			('3240301',	'Car',	1, f_and(	global_stat ('bksk', 10),
											player_score ('kills', 18))),


			#Meritorious Unit Ribbon
			('3211305',	'Mur',	1, f_and(	player_stat ('timeInSquad', 1560),
											player_score ('rplScore', 40))),


			#Infantry Officer Ribbon
			('3150914',	'Ior',	1, f_and(	global_stat ('twsc', 250),
											player_stat ('timeAsSql', 1500))),


			#Staff Officer Ribbon
			('3151920',	'Sor',	1, f_and(	player_stat ('timeAsCmd', 1680),
											player_score ('cmdScore', 50))),


			#Distinguished Service Ribbon
			('3190409',	'Dsr',	1, f_and(	global_stat ('tsqm', 36000),
											global_stat ('tsql', 36000),
											global_stat ('tcdr', 36000),
											player_score ('rplScore', 15))),


			#War College Ribbon
			('3242303',	'Wcr',	1, f_and(	global_stat ('tcdr', 180000),
											f_div (global_stat ('wins'), global_stat('loss'), 3),
											player_score ('cmdScore', 45))), 


			#Valorous Unit Ribbon
			('3212201',	'Vur',	1, f_and(	global_stat ('tsqm', 90000),
											global_stat ('tsql', 90000),
											player_score ('rplScore', 45))),


			#Legion of Merit Ribbon
			('3241213',	'Lmr',	1, f_and(	global_stat ('time', 720000),
											global_stat ('bksk', 10),
											global_stat ('wdsk', 8),
											player_score ('rplScore', 50))),


		#####Crew Service Ribbon
			('3190318',	'Csr',	1, f_and(	f_plus(
												player_score ('driverSpecials'), 
												player_score ('driverAssists'), 13),
											player_score ('kills', 5))),


			#Armoured Service Ribbon
			('3190118',	'Arr',	1, f_and(	object_stat ('vehicles', 'rtime', VEHICLE_TYPE_ARMOR, 1200),
											object_stat ('vehicles', 'kills', VEHICLE_TYPE_ARMOR, 19))),


			#Aerial Service Ribbon
			('3190105',	'Aer',	1, f_and(	object_stat ('vehicles', 'rtime', VEHICLE_TYPE_AVIATOR, 900),
											object_stat ('vehicles', 'kills', VEHICLE_TYPE_AVIATOR, 19))),


			#Helicopter Service Ribbon
			('3190803',	'Hsr',	1, f_and(	object_stat ('vehicles', 'rtime', VEHICLE_TYPE_HELICOPTER, 900),
											object_stat ('vehicles', 'kills', VEHICLE_TYPE_HELICOPTER, 19))),


			#Air-Defence Ribbon
			('3040109',	'Adr',	1, f_and(	object_stat ('vehicles', 'rtime', VEHICLE_TYPE_AIRDEFENSE, 180),
											object_stat ('vehicles', 'kills', VEHICLE_TYPE_AIRDEFENSE, 11))),


			#Ground Defence Ribbon
			('3040718',	'Gdr',	1, f_and(	object_stat ('vehicles', 'rtime', VEHICLE_TYPE_GRNDDEFENSE, 180),
											object_stat ('vehicles', 'kills', VEHICLE_TYPE_GRNDDEFENSE, 5))),


			#Airborne Ribbon
			('3240102',	'Ar',	1, f_and(	object_stat ('vehicles', 'rtime', VEHICLE_TYPE_PARACHUTE, 30))),


			#Good Conduct Ribbon 
			('3240703',	'gcr',	1, f_and(	global_stat ('time', 180000),
											player_score ('kills', 14),
											f_not (		f_plus(	player_score ('TKs'),
														f_plus(player_score ('teamDamages'), player_score ('teamVehicleDamages')),
										1)
								))),

		#Medals

			#Purple Heart
			('2191608',	'ph',	0, f_and(	player_score ('kills', 5),
											player_score ('dkRatio', 4))),

			#Gold Star
			#(2051907,


			#Silver Star
			#


			#Bronze Star
			#

			#Meritorious Service Medal
			('2191319',	'Msm',	2, f_and(	global_stat_multiple_times ('time', 900000, '2191319'),
											global_stat_multiple_times ('heal', 1000, '2191319'),
											global_stat_multiple_times ('rpar', 1000, '2191319'),
											global_stat_multiple_times ('rsup', 1000, '2191319'))),
		

			#Combat Action Medal
			('2190303',	'Cam',	2, f_and(	global_stat_multiple_times ('time', 900000, '2190303'),
											global_stat_multiple_times ('kill', 25000, '2190303'),
											global_stat ('bksk', 25),
											player_stat ('timePlayed', 1980))),
								

			#Air Combat Medal
			('2190309',	'Acm',	2, f_and(	global_stat_multiple_times ('vtm-1', 720000, '2190309'),
											global_stat_multiple_times ('vkl-1', 10000, '2190309'),
											#global_stat_multiple_times ('vac-1', 0.25, '2190309'),
											object_stat ('vehicles', 'kills', VEHICLE_TYPE_AVIATOR, 25))),


			#Armour Combat Medal
			('2190318',	'Arm',	2, f_and(	global_stat_multiple_times ('vtm-0', 900000, '2190318'),
											global_stat_multiple_times ('vkl-0', 10000, '2190318'),
											#global_stat_multiple_times ('vac-0', 0.25, '2190318'),
											object_stat ('vehicles', 'kills', VEHICLE_TYPE_ARMOR, 25))),


			#Helicopter Combat Medal
			('2190308',	'Hcm',	2, f_and(	global_stat_multiple_times ('vtm-3', 900000, '2190308'),
											global_stat_multiple_times ('vkl-3', 20000, '2190308'),
											#global_stat_multiple_times ('vac-3', 0.25, '2190308'),
											object_stat ('vehicles', 'kills', VEHICLE_TYPE_HELICOPTER, 30))),

			#Good Conduct MEDAL 
			('2190703',	'gcm',	2, f_and(	global_stat_multiple_times ('time', 900000, '2190703'),
								player_score ('kills', 27),
								f_not (		f_plus(	player_score ('TKs'),
										f_plus(player_score ('teamDamages'), player_score ('teamVehicleDamages')),
										1))
								)),
			#Combat Infantry Medal
			('2020903',	'Cim',	1, f_and(	global_stat ('time', 1800000),
											has_medal ('1031406_1'),
											has_medal ('1031619_1'),
											has_medal ('1031119_1'),
											has_medal ('1031120_1'),
											has_medal ('1031109_1'),
											has_medal ('1031115_1'),
											has_medal ('1031121_1'),
											has_medal ('1031105_1'),
											has_medal ('1031113_1'),
											player_stat ('timePlayed', 2040))),


			#Marksman Infantry Medal
			('2020913',	'Mim',	1, f_and(	has_medal ('2020903'),
											has_medal ('1031406_2'),
											has_medal ('1031619_2'),
											has_medal ('1031119_2'),
											has_medal ('1031120_2'),
											has_medal ('1031109_2'),
											has_medal ('1031115_2'),
											has_medal ('1031121_2'),
											has_medal ('1031105_2'),
											has_medal ('1031113_2'),
											player_stat ('timePlayed', 2040))),


			#Sharpshooter Infantry Medal
			('2020919',	'Sim',	1, f_and(	has_medal ('2020913'),
											has_medal ('1031406_3'),
											has_medal ('1031619_3'),
											has_medal ('1031119_3'),
											has_medal ('1031120_3'),
											has_medal ('1031109_3'),
											has_medal ('1031115_3'),
											has_medal ('1031121_3'),
											has_medal ('1031105_3'),
											has_medal ('1031113_3'),
											player_stat ('timePlayed', 2040))),


			#Medal of Valour
			('2021322',	'Mvm',	2, f_and(	global_stat_multiple_times ('time', 900000, '2021322'),
											global_stat_multiple_times ('dsab', 5000, '2021322'),
											global_stat_multiple_times ('dfcp', 1000,  '2021322'),
											global_stat_multiple_times ('twsc', 30000, '2021322'))),


			#Distinguished Service Medal
			('2020419',	'Dsm',	2, f_and(	global_stat_multiple_times ('tcdr', 360000, '2020419'),
											global_stat_multiple_times ('tsql', 360000, '2020419'),
											global_stat_multiple_times ('tsqm', 360000, '2020419'),
											player_score ('rplScore', 45))),


			# These are backend olny:
			#Navy Cross
			#('2021403',	'Ncm',	2, f_and(	global_stat_multiple_times ('atm-0', 16200000, '2021403'),
			#								global_stat_multiple_times ('abr-0', 100, '2021403'),
			#								global_stat_multiple_times ('awn-0', 500, '2021403'))),

			#Golden Scimitar
			#('2020719',	'Gsm',	2, f_and(	global_stat_multiple_times ('atm-1', 16200000, '2020719'),
			#								global_stat_multiple_times ('abr-1', 100, '2020719'),
			#								global_stat_multiple_times ('awn-1', 500, '2020719'))),


			#People's Medallion
			#('2021613',	'pmm',	2, f_and(	global_stat_multiple_times ('atm-2', 16200000, '2021613'),
			#								global_stat_multiple_times ('abr-2', 100, '2021613'),
			#								global_stat_multiple_times ('awn-2', 500, '2021613'))),


			 )




rank_data = (

# Level 1:
	(1,	'rank',		f_plus (global_stat ('scor'), player_score ('score'), 150)),
# Level 2:
	(2,	'rank',		f_and(
						has_rank(1),	
						f_plus (global_stat ('scor'), player_score ('score'), 500))),
# Level 3:
	(3,	'rank',		f_and(
						has_rank(2),
						f_plus (global_stat ('scor'), player_score ('score'), 800))),
# Level 4:
	(4,	'rank',		f_and(
						has_rank(3),
						f_plus (global_stat ('scor'), player_score ('score'), 2500))),
# Level 5:
	(5,	'rank',		f_and(
						has_rank(4),
						f_plus (global_stat ('scor'), player_score ('score'), 5000))),
# Level 6:
	(6,	'rank',		f_and(
						has_rank(5),
						f_plus (global_stat ('scor'), player_score ('score'), 8000))),
# Level 7:
	(7,	'rank',		f_and(
						has_rank(6),
						f_plus (global_stat ('scor'), player_score ('score'), 20000))),

	(8,	'rank',		f_and(
						has_rank(6),
						f_plus (global_stat ('scor'), player_score ('score'), 20000),
						has_medal('1031406_1'), #knife
						has_medal('1031619_1'), #pistol
						has_medal('1031119_1'), #assault
						has_medal('1031120_1'), #AT
						has_medal('1031109_1'), #Sniper
						has_medal('1031115_1'), #spec op
						has_medal('1031121_1'), #Support
						has_medal('1031105_1'), #Eng
						has_medal('1031113_1')  #medic
				)),

# Level 8:
	(9,	'rank',		f_and(
						f_or(has_rank(7), has_rank(8)),
						f_plus (global_stat ('scor'), player_score ('score'), 50000))),
				
	(10,	'rank',		f_and(
						f_or(has_rank(7), has_rank(8)),
						f_plus (global_stat ('scor'), player_score ('score'), 50000),
						has_medal('1220118_1'), # armour
						has_medal('1222016_1'), # transport
						has_medal('1220803_1'), # helicopter
						has_medal('1220122_1'), # aviator
						has_medal('1220104_1'), # Air defence
						has_medal('1031923_1')  # Ground Defence
				)),
						

# Level 10:
	(11,	'rank',		f_and(
					f_plus (global_stat ('scor'), player_score ('score'), 250000),
					has_medal('6666666'))), # highest rank this month, never awarded from here


	(12,	'rank',		f_and(
						f_or(f_or(has_rank(9), has_rank(10)), has_rank(11)),
						f_plus (global_stat ('scor'), player_score ('score'), 200000))),

	)

