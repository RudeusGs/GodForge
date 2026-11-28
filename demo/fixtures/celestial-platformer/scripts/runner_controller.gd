class_name RunnerController
extends CharacterBody2D

signal dash_used

@export var gravity: float = 980.0
@export var jump_velocity: float = -420.0

func trigger_dash() -> void:
	dash_used.emit()
