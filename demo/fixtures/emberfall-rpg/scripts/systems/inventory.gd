class_name InventorySystem
extends RefCounted

var items: Array[String] = []

func add_item(item_id: String) -> void:
	items.append(item_id)

func count_items() -> int:
	return items.size()
