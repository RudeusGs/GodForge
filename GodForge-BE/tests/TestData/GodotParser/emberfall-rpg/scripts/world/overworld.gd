class_name OverworldController
extends Node2D

signal quest_updated(quest_title: String)

@export var region_name: String = "Ashen Valley"
@export var stats: Resource

const QUEST_TRACKER = preload("res://scripts/systems/quest_tracker.gd")

func _ready() -> void:
	quest_updated.emit("Rekindle the Ember")

func enter_region(new_region: String) -> void:
	region_name = new_region
	quest_updated.emit("Explore " + region_name)
