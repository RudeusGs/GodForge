extends CanvasLayer

func _on_player_health_changed(current_hp: int, max_hp: int) -> void:
	var bar := $TopBar/HealthBar as ProgressBar
	if bar:
		bar.max_value = max_hp
		bar.value = current_hp

func _on_quest_updated(quest_title: String) -> void:
	var label := $TopBar/QuestLabel as Label
	if label:
		label.text = "Active Quest: " + quest_title
