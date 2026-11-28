class_name DungeonGenerator
extends Node2D

signal floor_generated(depth: int)

@export var floor_depth: int = 1

const LOOT = preload("res://scripts/loot_table.gd")

func generate_floor(depth: int) -> void:
	floor_depth = depth
	floor_generated.emit(depth)
