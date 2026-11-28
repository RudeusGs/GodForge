class_name EmberPlayer
extends CharacterBody2D

signal health_changed(current_hp: int, max_hp: int)
signal defeated

@export var move_speed: float = 220.0
@export var max_hp: int = 100

const INVENTORY_SCRIPT = preload("res://scripts/systems/inventory.gd")

var current_hp: int = 100

func _ready() -> void:
	current_hp = max_hp
	health_changed.emit(current_hp, max_hp)

func apply_damage(amount: int) -> void:
	current_hp = max(0, current_hp - amount)
	health_changed.emit(current_hp, max_hp)
	if current_hp == 0:
		defeated.emit()

func heal(amount: int) -> void:
	current_hp = min(max_hp, current_hp + amount)
	health_changed.emit(current_hp, max_hp)
