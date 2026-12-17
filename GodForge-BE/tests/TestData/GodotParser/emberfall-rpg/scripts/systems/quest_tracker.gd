class_name QuestTracker
extends RefCounted

const INVENTORY = preload("res://scripts/systems/inventory.gd")

var active_quests: Array[String] = ["rekindle_ember"]

func complete_quest(quest_id: String) -> void:
	active_quests.erase(quest_id)
