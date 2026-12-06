import host


class ObjectManager:
	def __init__(self):
		print "ObjectManager created"
		
	def spawnObject(self, name, pos):
		return host.omgr_spawnObject(name, pos)

	def destroyObject(self, obj):
		return host.omgr_destroyObject(obj)
		
	def getObjectByID(self, id):
		return host.omgr_getObjectByID(id)

	def getObjectsOfType(self, type):
		return host.omgr_getObjectsOfType(type)

	def getObjectsOfTemplate(self, templ):
		return host.omgr_getObjectsOfTemplate(templ)

	def getRootParent(self, obj):
		parent = obj.getParent()
		
		if parent == None:
			return obj
			
		return self.getRootParent(parent)
