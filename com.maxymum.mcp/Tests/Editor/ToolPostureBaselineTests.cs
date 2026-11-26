// Copyright 2026 MAXYMUM B.V.
// SPDX-License-Identifier: FSL-1.1-MIT
// Licensed under the terms in LICENSE.md at the root of this repository.

using NUnit.Framework;

namespace Maxymum.Mcp.Editor.Tests
{
    /// <summary>
    /// Locks the safety posture of every tool in com.maxymum.mcp.Tools.
    /// A failure prints the current posture to paste in after review.
    /// </summary>
    [TestFixture]
    public class ToolPostureBaselineTests
    {
        [Test]
        public void TheToolPostureMatchesTheCommittedBaseline()
        {
            ToolPosture.AssertMatches("com.maxymum.mcp.Tools", Baseline, floor: 480);
        }

        // name                               approval  undo scene always
        private const string Baseline = @"
animation_add_blend_tree               APPROVAL  undo:N scene:N always:Y  effect:MutatesAdditively
animation_add_event                    APPROVAL  undo:N scene:N always:Y  effect:MutatesAdditively
animation_add_layer                    APPROVAL  undo:N scene:N always:Y  effect:MutatesAdditively
animation_add_parameter                APPROVAL  undo:N scene:N always:Y  effect:MutatesAdditively
animation_add_state                    APPROVAL  undo:N scene:N always:Y  effect:MutatesAdditively
animation_add_state_behaviour          APPROVAL  undo:N scene:N always:Y  effect:MutatesAdditively
animation_add_sub_state_machine        APPROVAL  undo:N scene:N always:Y  effect:MutatesAdditively
animation_add_transition               APPROVAL  undo:N scene:N always:Y  effect:MutatesAdditively
animation_create_avatar_mask           APPROVAL  undo:N scene:N always:Y  effect:MutatesAdditively
animation_create_clip                  APPROVAL  undo:N scene:N always:Y  effect:MutatesAdditively
animation_create_controller            APPROVAL  undo:N scene:N always:Y  effect:MutatesAdditively
animation_get_clip_curves              free      undo:N scene:N always:Y
animation_get_clip_info                free      undo:N scene:N always:Y
animation_get_controller_info          free      undo:N scene:N always:Y
animation_get_curve                    free      undo:N scene:N always:Y
animation_list_clips                   free      undo:N scene:N always:Y
animation_list_controllers             free      undo:N scene:N always:Y
animation_play_clip                    APPROVAL  undo:N scene:N always:Y
animation_remove_event                 APPROVAL  undo:N scene:N always:Y
animation_remove_layer                 APPROVAL  undo:N scene:N always:Y
animation_remove_parameter             APPROVAL  undo:N scene:N always:Y
animation_remove_state                 APPROVAL  undo:N scene:N always:Y
animation_remove_transition            APPROVAL  undo:N scene:N always:Y
animation_sample_pose                  free      undo:N scene:Y always:Y
animation_set_animator_property        APPROVAL  undo:N scene:N always:Y
animation_set_clip_settings            APPROVAL  undo:N scene:N always:Y
animation_set_curve                    APPROVAL  undo:N scene:N always:Y
animation_set_default_state            APPROVAL  undo:N scene:N always:Y
animation_set_layer_properties         APPROVAL  undo:N scene:N always:Y
animation_set_object_curve             APPROVAL  undo:N scene:N always:Y
animation_set_transition               APPROVAL  undo:N scene:N always:Y
asset_copy                             APPROVAL  undo:N scene:N always:Y  effect:MutatesAdditively
asset_create_folder                    APPROVAL  undo:N scene:N always:Y  effect:MutatesAdditively
asset_delete                           APPROVAL  undo:N scene:N always:Y
asset_find                             free      undo:N scene:N always:Y
asset_find_missing_references          free      undo:N scene:N always:Y
asset_find_unused                      free      undo:N scene:N always:Y
asset_get_dependencies                 free      undo:N scene:N always:Y
asset_get_dependency_tree              free      undo:N scene:N always:Y
asset_get_import_settings              free      undo:N scene:N always:Y
asset_get_info                         free      undo:N scene:N always:Y
asset_get_labels                       free      undo:N scene:N always:Y
asset_get_references_in_scene          free      undo:N scene:N always:Y
asset_get_reverse_dependencies         free      undo:N scene:N always:Y
asset_import                           APPROVAL  undo:N scene:N always:Y
asset_list_folder                      free      undo:N scene:N always:Y
asset_move                             APPROVAL  undo:N scene:N always:Y
asset_refresh                          APPROVAL  undo:N scene:N always:Y
asset_rename                           APPROVAL  undo:N scene:N always:Y
asset_set_import_settings              APPROVAL  undo:N scene:N always:Y
asset_set_labels                       APPROVAL  undo:N scene:N always:Y
asset_validate                         free      undo:N scene:N always:Y
assetbundle_build                      APPROVAL  undo:N scene:N always:Y
assetbundle_get_assets                 free      undo:N scene:N always:Y
assetbundle_list                       free      undo:N scene:N always:Y
assetbundle_set_name                   APPROVAL  undo:N scene:N always:Y
assetstore_import                      APPROVAL  undo:N scene:N always:Y
assetstore_import_status               free      undo:N scene:N always:Y
assetstore_open                        APPROVAL  undo:N scene:N always:Y
assetstore_search                      free      undo:N scene:N always:Y
audio_add_source                       APPROVAL  undo:Y scene:Y always:Y
audio_analyze_clip                     free      undo:N scene:N always:Y
audio_get_clip_info                    free      undo:N scene:N always:Y
audio_get_import_settings              free      undo:N scene:N always:Y
audio_get_settings                     free      undo:N scene:N always:Y
audio_get_source_info                  free      undo:N scene:N always:Y
audio_list_clips                       free      undo:N scene:N always:Y
audio_preview_clip                     APPROVAL  undo:N scene:N always:Y
audio_render_waveform                  free      undo:N scene:N always:Y
audio_set_import_settings              APPROVAL  undo:N scene:N always:Y
audio_set_source_clip                  APPROVAL  undo:Y scene:Y always:Y
audio_set_source_config                APPROVAL  undo:Y scene:Y always:Y
audio_set_source_mixer_group           APPROVAL  undo:Y scene:Y always:Y
audiomixer_add_group                   APPROVAL  undo:N scene:N always:Y  effect:MutatesAdditively
audiomixer_create                      APPROVAL  undo:N scene:N always:Y  effect:MutatesAdditively
audiomixer_expose_parameter            APPROVAL  undo:N scene:N always:Y
audiomixer_clear_float                 APPROVAL  undo:N scene:N always:Y
audiomixer_get_float                   free      undo:N scene:N always:Y
audiomixer_get_info                    free      undo:N scene:N always:Y
audiomixer_list                        free      undo:N scene:N always:Y
audiomixer_set_float                   APPROVAL  undo:N scene:N always:Y
audiomixer_transition_snapshot         APPROVAL  undo:N scene:N always:Y
batch_execute                          APPROVAL  undo:N scene:N always:N
build_add_scene                        APPROVAL  undo:N scene:N always:Y  effect:MutatesAdditively
build_dotnet                           free      undo:N scene:N always:Y
build_get_player_settings              free      undo:N scene:N always:Y
build_get_report                       free      undo:N scene:N always:Y
build_get_settings                     free      undo:N scene:N always:Y
build_get_solution_path                free      undo:N scene:N always:Y
build_player                           APPROVAL  undo:N scene:N always:Y
build_remove_scene                     APPROVAL  undo:N scene:N always:Y
build_set_player_settings              APPROVAL  undo:N scene:N always:Y
build_set_scene_order                  APPROVAL  undo:N scene:N always:Y
build_switch_platform                  APPROVAL  undo:N scene:N always:Y
buildprofile_activate                  APPROVAL  undo:N scene:N always:Y
buildprofile_list                      free      undo:N scene:N always:Y
camera_get_info                        free      undo:N scene:N always:Y
camera_get_visible_objects             free      undo:N scene:N always:Y
camera_list                            free      undo:N scene:N always:Y
camera_set_main                        APPROVAL  undo:Y scene:Y always:Y
camera_set_properties                  APPROVAL  undo:Y scene:Y always:Y
camera_set_render_type                 APPROVAL  undo:Y scene:Y always:Y
camera_set_stack                       APPROVAL  undo:Y scene:Y always:Y
camera_set_target_texture              APPROVAL  undo:Y scene:Y always:Y
checkpoint_create                      APPROVAL  undo:N scene:N always:Y
checkpoint_delete                      APPROVAL  undo:N scene:N always:Y
checkpoint_diff                        free      undo:N scene:N always:Y
checkpoint_list                        free      undo:N scene:N always:Y
checkpoint_restore                     APPROVAL  undo:N scene:N always:Y
cinemachine_add_component              APPROVAL  undo:Y scene:Y always:Y
cinemachine_add_follow                 APPROVAL  undo:Y scene:Y always:Y
cinemachine_add_rotation_composer      APPROVAL  undo:Y scene:Y always:Y
cinemachine_create_vcam                APPROVAL  undo:Y scene:Y always:Y
cinemachine_list                       free      undo:N scene:N always:Y
cinemachine_set_lens                   APPROVAL  undo:Y scene:Y always:Y
cinemachine_set_priority               APPROVAL  undo:Y scene:Y always:Y
cinemachine_set_target                 APPROVAL  undo:Y scene:Y always:Y
component_add                          APPROVAL  undo:Y scene:Y always:Y
component_copy                         APPROVAL  undo:N scene:N always:Y
component_get_properties               free      undo:N scene:N always:Y
component_get_property                 free      undo:N scene:N always:Y
component_get_schema                   free      undo:N scene:N always:Y
component_list                         free      undo:N scene:N always:Y
component_list_available               free      undo:N scene:N always:Y
component_paste                        APPROVAL  undo:N scene:N always:Y
component_remove                       APPROVAL  undo:Y scene:Y always:Y  effect:Mutates
component_set_array                    APPROVAL  undo:Y scene:Y always:Y  effect:Mutates
component_set_enabled                  APPROVAL  undo:Y scene:Y always:Y
component_set_properties               APPROVAL  undo:Y scene:Y always:Y
component_set_property                 APPROVAL  undo:Y scene:Y always:Y
console_clear                          free      undo:N scene:N always:Y  effect:Mutates
console_get_error_count                free      undo:N scene:N always:Y
console_get_logs                       free      undo:N scene:N always:Y
console_log                            free      undo:N scene:N always:Y
console_set_error_pause                APPROVAL  undo:N scene:N always:Y
debug_snapshot                         free      undo:N scene:N always:Y
debug_wait_for_compilation             free      undo:N scene:N always:Y
debug_wait_for_log_match               free      undo:N scene:N always:Y
debug_wait_for_play_mode               free      undo:N scene:N always:Y
debug_wait_for_seconds                 free      undo:N scene:N always:Y
dependency_declarers                   free      undo:N scene:N always:Y
dependency_impact                      free      undo:N scene:N always:Y
dependency_types_for_script            free      undo:N scene:N always:Y
dependency_usages                      free      undo:N scene:N always:Y
editor_execute_menu                    APPROVAL  undo:N scene:N always:Y
editor_focus_window                    free      undo:N scene:N always:Y
editor_get_info                        free      undo:N scene:N always:Y
editor_get_layers                      free      undo:N scene:N always:Y
editor_get_play_mode_state             free      undo:N scene:N always:Y
editor_get_project_id                  free      undo:N scene:N always:Y
editor_get_selection                   free      undo:N scene:N always:Y
editor_get_tags                        free      undo:N scene:N always:Y
editor_get_undo_history                free      undo:N scene:N always:Y
editor_list_menus                      free      undo:N scene:N always:Y
editor_list_windows                    free      undo:N scene:N always:Y
editor_log_tail                        free      undo:N scene:N always:Y
editor_maximize_window                 free      undo:N scene:N always:Y
editor_open_asset                      free      undo:N scene:N always:Y
editor_pause                           APPROVAL  undo:N scene:N always:Y
editor_ping_object                     free      undo:N scene:N always:Y
editor_play                            APPROVAL  undo:N scene:N always:Y
editor_redo_op                         APPROVAL  undo:N scene:N always:Y
editor_revert_to_group                 APPROVAL  undo:N scene:N always:Y
editor_set_selection                   APPROVAL  undo:N scene:N always:Y
editor_step                            APPROVAL  undo:N scene:N always:Y
editor_stop                            APPROVAL  undo:N scene:N always:Y
editor_undo_op                         APPROVAL  undo:N scene:N always:Y
editorsettings_get_enter_play_mode     free      undo:N scene:N always:Y
editorsettings_set_enter_play_mode     APPROVAL  undo:N scene:N always:Y
editorstate_get_dirty_state            free      undo:N scene:N always:Y
editorstate_save_assets                APPROVAL  undo:N scene:N always:Y
event_add_listener                     APPROVAL  undo:Y scene:Y always:Y
event_list_listeners                   free      undo:N scene:N always:Y
event_remove_listener                  APPROVAL  undo:Y scene:Y always:Y  effect:Mutates
event_set_listener_state               APPROVAL  undo:Y scene:Y always:Y
framedebugger_get_event                free      undo:N scene:N always:Y
framedebugger_list_events              free      undo:N scene:N always:Y
gameobject_check_fit                   free      undo:N scene:N always:Y
gameobject_create                      APPROVAL  undo:Y scene:Y always:Y
gameobject_create_primitive            APPROVAL  undo:Y scene:Y always:Y
gameobject_destroy                     APPROVAL  undo:Y scene:Y always:Y  effect:Mutates
gameobject_duplicate                   APPROVAL  undo:Y scene:Y always:Y
gameobject_find                        free      undo:N scene:N always:Y
gameobject_get_bounds                  free      undo:N scene:N always:Y
gameobject_get_info                    free      undo:N scene:N always:Y
gameobject_get_static_flags            free      undo:N scene:N always:Y
gameobject_query                       free      undo:N scene:N always:Y
gameobject_rename                      APPROVAL  undo:Y scene:Y always:Y
gameobject_reparent                    APPROVAL  undo:Y scene:Y always:Y
gameobject_set_active                  APPROVAL  undo:Y scene:Y always:Y
gameobject_set_layer                   APPROVAL  undo:Y scene:Y always:Y
gameobject_set_static                  APPROVAL  undo:Y scene:Y always:Y
gameobject_set_static_flags            APPROVAL  undo:Y scene:Y always:Y
gameobject_set_tag                     APPROVAL  undo:Y scene:Y always:Y
gameview_get_resolution                free      undo:N scene:N always:Y
gameview_set_resolution                APPROVAL  undo:N scene:N always:Y
git_blame_line                         free      undo:N scene:N always:Y
git_check_meta                         free      undo:N scene:N always:Y
git_diff                               free      undo:N scene:N always:Y
git_list_refs                          free      undo:N scene:N always:Y
git_log                                free      undo:N scene:N always:Y
git_show                               free      undo:N scene:N always:Y
git_show_file                          free      undo:N scene:N always:Y
git_status                             free      undo:N scene:N always:Y
input_add_action                       APPROVAL  undo:N scene:N always:Y  effect:MutatesAdditively
input_add_action_map                   APPROVAL  undo:N scene:N always:Y  effect:MutatesAdditively
input_add_bindings                     APPROVAL  undo:N scene:N always:Y
input_create_asset                     APPROVAL  undo:N scene:N always:Y
input_enable_code_gen                  APPROVAL  undo:N scene:N always:Y
input_get_asset_info                   free      undo:N scene:N always:Y
input_list_assets                      free      undo:N scene:N always:Y
input_remove_action                    APPROVAL  undo:N scene:N always:Y
input_remove_action_map                APPROVAL  undo:N scene:N always:Y
input_remove_binding                   APPROVAL  undo:N scene:N always:Y
input_set_binding                      APPROVAL  undo:N scene:N always:Y
layer_create                           APPROVAL  undo:N scene:N always:Y  effect:MutatesAdditively
layer_remove                           APPROVAL  undo:N scene:N always:Y
lighting_add_light_probe_group         APPROVAL  undo:Y scene:Y always:Y
lighting_add_reflection_probe          APPROVAL  undo:Y scene:Y always:Y
lighting_bake                          APPROVAL  undo:N scene:N always:Y
lighting_cancel_bake                   APPROVAL  undo:N scene:N always:Y
lighting_create                        APPROVAL  undo:Y scene:Y always:Y
lighting_get_bake_status               free      undo:N scene:N always:Y
lighting_get_environment               free      undo:N scene:N always:Y
lighting_get_info                      free      undo:N scene:N always:Y
lighting_get_settings                  free      undo:N scene:N always:Y
lighting_list                          free      undo:N scene:N always:Y
lighting_set_ambient                   APPROVAL  undo:N scene:Y always:Y
lighting_set_color                     APPROVAL  undo:Y scene:Y always:Y
lighting_set_environment               APPROVAL  undo:N scene:Y always:Y
lighting_set_intensity                 APPROVAL  undo:Y scene:Y always:Y
lighting_set_range                     APPROVAL  undo:Y scene:Y always:Y
lighting_set_settings                  APPROVAL  undo:N scene:Y always:Y
localization_add_locale                APPROVAL  undo:N scene:N always:Y  effect:MutatesAdditively
localization_create_string_table       APPROVAL  undo:N scene:N always:Y  effect:MutatesAdditively
localization_get_strings               free      undo:N scene:N always:Y
localization_list_locales              free      undo:N scene:N always:Y
localization_list_string_tables        free      undo:N scene:N always:Y
localization_remove_key                APPROVAL  undo:N scene:N always:Y
localization_set_string                APPROVAL  undo:N scene:N always:Y
lodgroup_get_lods                      free      undo:N scene:N always:Y
lodgroup_set_lods                      APPROVAL  undo:Y scene:Y always:Y  effect:Mutates
material_assign                        APPROVAL  undo:Y scene:Y always:Y
material_create                        APPROVAL  undo:N scene:N always:Y  effect:MutatesAdditively
material_get_assigned                  free      undo:N scene:N always:Y
material_get_info                      free      undo:N scene:N always:Y
material_get_schema                    free      undo:N scene:N always:Y
material_list_shaders                  free      undo:N scene:N always:Y
material_set_color                     APPROVAL  undo:Y scene:N always:Y
material_set_float                     APPROVAL  undo:Y scene:N always:Y
material_set_keyword                   APPROVAL  undo:Y scene:N always:Y
material_set_properties                APPROVAL  undo:Y scene:N always:Y
material_set_shader                    APPROVAL  undo:Y scene:N always:Y  effect:Mutates
material_set_texture                   APPROVAL  undo:Y scene:N always:Y
mcp_get_client_info                    free      undo:N scene:N always:Y
mcp_get_context                        free      undo:N scene:N always:Y
mcp_get_stats                          free      undo:N scene:N always:Y
mcp_list_contexts                      free      undo:N scene:N always:Y
mcp_list_groups                        free      undo:N scene:N always:Y
mcp_list_skills                        free      undo:N scene:N always:Y
mcp_read_skill                         free      undo:N scene:N always:Y
mcp_set_toolset                        APPROVAL  undo:N scene:N always:Y
memory_set_baseline                    free      undo:N scene:N always:Y
memory_top_objects                     free      undo:N scene:N always:Y
mesh_create_from_arrays                APPROVAL  undo:N scene:N always:Y
mesh_create_quad                       APPROVAL  undo:N scene:N always:Y
mesh_get_info                          free      undo:N scene:N always:Y
model_extract_materials                APPROVAL  undo:N scene:N always:Y
model_get_import_settings              free      undo:N scene:N always:Y
model_quality_check                    free      undo:N scene:N always:Y
model_set_clip_animations              APPROVAL  undo:N scene:N always:Y
model_set_import_settings              APPROVAL  undo:N scene:N always:Y
model_stats                            free      undo:N scene:N always:Y
navmesh_add_agent                      APPROVAL  undo:Y scene:Y always:Y
navmesh_add_obstacle                   APPROVAL  undo:Y scene:Y always:Y
navmesh_bake                           APPROVAL  undo:N scene:N always:Y
navmesh_calculate_path                 free      undo:N scene:N always:Y
navmesh_get_coverage                   free      undo:N scene:N always:Y
navmesh_get_settings                   free      undo:N scene:N always:Y
navmesh_raycast                        free      undo:N scene:N always:Y
navmesh_sample_position                free      undo:N scene:N always:Y
occlusion_bake                         APPROVAL  undo:N scene:N always:Y
occlusion_cancel                       APPROVAL  undo:N scene:N always:Y
occlusion_clear                        APPROVAL  undo:N scene:N always:Y
occlusion_get_status                   free      undo:N scene:N always:Y
package_add                            APPROVAL  undo:N scene:N always:Y
package_create_local                   APPROVAL  undo:N scene:N always:Y
package_embed                          APPROVAL  undo:N scene:N always:Y
package_get_info                       free      undo:N scene:N always:Y
package_list                           free      undo:N scene:N always:Y
package_list_local                     free      undo:N scene:N always:Y
package_pack                           APPROVAL  undo:N scene:N always:Y
package_remove                         APPROVAL  undo:N scene:N always:Y
package_update                         APPROVAL  undo:N scene:N always:Y
packagemanager_search                  free      undo:N scene:N always:Y
particle_create                        APPROVAL  undo:Y scene:Y always:Y
particle_get                           free      undo:N scene:N always:Y
particle_get_module                    free      undo:N scene:N always:Y
particle_play                          APPROVAL  undo:N scene:N always:Y
particle_set_color_over_lifetime       APPROVAL  undo:Y scene:Y always:Y
particle_set_emission                  APPROVAL  undo:Y scene:Y always:Y
particle_set_main                      APPROVAL  undo:Y scene:Y always:Y
particle_set_module                    APPROVAL  undo:Y scene:Y always:Y
particle_set_renderer                  APPROVAL  undo:Y scene:Y always:Y
particle_set_shape                     APPROVAL  undo:Y scene:Y always:Y
particle_set_size_over_lifetime        APPROVAL  undo:Y scene:Y always:Y
particle_stop                          APPROVAL  undo:N scene:N always:Y
perforce_annotate                      free      undo:N scene:N always:Y
perforce_check_meta                    free      undo:N scene:N always:Y
perforce_describe                      free      undo:N scene:N always:Y
perforce_diff                          free      undo:N scene:N always:Y
perforce_log                           free      undo:N scene:N always:Y
perforce_opened_by_others              free      undo:N scene:N always:Y
perforce_show_file                     free      undo:N scene:N always:Y
perforce_status                        free      undo:N scene:N always:Y
physics2d_add_collider                 APPROVAL  undo:Y scene:Y always:Y
physics2d_add_joint                    APPROVAL  undo:Y scene:Y always:Y
physics2d_add_rigidbody                APPROVAL  undo:Y scene:Y always:Y
physics2d_create_material              APPROVAL  undo:N scene:N always:Y  effect:MutatesAdditively
physics2d_get_contacts                 free      undo:N scene:N always:Y
physics2d_get_layer_collision_matrix   free      undo:N scene:N always:Y
physics2d_get_settings                 free      undo:N scene:N always:Y
physics2d_overlap_box                  free      undo:N scene:N always:Y
physics2d_overlap_circle               free      undo:N scene:N always:Y
physics2d_raycast                      free      undo:N scene:N always:Y
physics2d_raycast_all                  free      undo:N scene:N always:Y
physics2d_set_collider_material        APPROVAL  undo:Y scene:Y always:Y
physics2d_set_gravity                  APPROVAL  undo:N scene:N always:Y
physics2d_set_layer_collision          APPROVAL  undo:N scene:N always:Y
physics3d_add_collider                 APPROVAL  undo:Y scene:Y always:Y
physics3d_add_joint                    APPROVAL  undo:Y scene:Y always:Y
physics3d_add_rigidbody                APPROVAL  undo:Y scene:Y always:Y
physics3d_box_cast                     free      undo:N scene:N always:Y
physics3d_capsule_cast                 free      undo:N scene:N always:Y
physics3d_create_material              APPROVAL  undo:N scene:N always:Y  effect:MutatesAdditively
physics3d_get_layer_collision_matrix   free      undo:N scene:N always:Y
physics3d_get_settings                 free      undo:N scene:N always:Y
physics3d_linecast                     free      undo:N scene:N always:Y
physics3d_overlap_box                  free      undo:N scene:N always:Y
physics3d_overlap_sphere               free      undo:N scene:N always:Y
physics3d_raycast                      free      undo:N scene:N always:Y
physics3d_raycast_all                  free      undo:N scene:N always:Y
physics3d_record_contacts              free      undo:N scene:N always:Y
physics3d_set_collider_material        APPROVAL  undo:Y scene:Y always:Y
physics3d_set_gravity                  APPROVAL  undo:N scene:N always:Y
physics3d_set_layer_collision          APPROVAL  undo:N scene:N always:Y
physics3d_sphere_cast                  free      undo:N scene:N always:Y
play_verify                            APPROVAL  undo:N scene:N always:Y
play_watch_values                      free      undo:N scene:N always:Y
playersettings_add_scripting_define    APPROVAL  undo:N scene:N always:Y
playersettings_get_scripting_defines   free      undo:N scene:N always:Y
playersettings_remove_scripting_define APPROVAL  undo:N scene:N always:Y
playersettings_set_android             APPROVAL  undo:N scene:N always:Y
playersettings_set_identity            APPROVAL  undo:N scene:N always:Y
playersettings_set_scripting           APPROVAL  undo:N scene:N always:Y
playersettings_set_scripting_defines   APPROVAL  undo:N scene:N always:Y
prefab_apply_overrides                 APPROVAL  undo:N scene:N always:Y
prefab_apply_property_override         APPROVAL  undo:N scene:N always:Y
prefab_close                           APPROVAL  undo:N scene:N always:Y
prefab_create                          APPROVAL  undo:N scene:N always:Y  effect:MutatesAdditively
prefab_create_variant                  APPROVAL  undo:N scene:N always:Y  effect:MutatesAdditively
prefab_get_info                        free      undo:N scene:N always:Y
prefab_get_overrides                   free      undo:N scene:N always:Y
prefab_instantiate                     APPROVAL  undo:Y scene:Y always:Y
prefab_open                            APPROVAL  undo:N scene:N always:Y
prefab_revert_overrides                APPROVAL  undo:N scene:N always:Y
prefab_revert_property_override        APPROVAL  undo:Y scene:N always:Y  effect:Mutates
prefab_set_properties                  APPROVAL  undo:N scene:N always:Y
prefab_unpack                          APPROVAL  undo:N scene:N always:Y
probuilder_create_shape                APPROVAL  undo:Y scene:Y always:Y
probuilder_extrude                     APPROVAL  undo:Y scene:N always:Y
probuilder_get_info                    free      undo:N scene:N always:Y
probuilder_merge_faces                 APPROVAL  undo:Y scene:N always:Y  effect:Mutates
probuilder_subdivide                   APPROVAL  undo:Y scene:Y always:Y
profiler_capture_info                  free      undo:N scene:N always:Y
profiler_find_marker                   free      undo:N scene:N always:Y
profiler_frame_range_summary           free      undo:N scene:N always:Y
profiler_frame_summary                 free      undo:N scene:N always:Y
profiler_gc_allocations                free      undo:N scene:N always:Y
profiler_load_capture                  free      undo:N scene:N always:Y
profiler_read_memory_snapshot          free      undo:N scene:N always:Y
profiler_record_markers                free      undo:N scene:N always:Y
profiler_related_samples_on_thread     free      undo:N scene:N always:Y
profiler_sample_details                free      undo:N scene:N always:Y
profiler_save_data                     APPROVAL  undo:N scene:N always:Y
profiler_set_enabled                   APPROVAL  undo:N scene:N always:Y
profiler_snapshot                      free      undo:N scene:N always:Y
profiler_take_memory_snapshot          APPROVAL  undo:N scene:N always:Y
profiler_threads                       free      undo:N scene:N always:Y
profiler_top_samples                   free      undo:N scene:N always:Y
project_get_map                        free      undo:N scene:N always:Y
projectsettings_get_properties         free      undo:N scene:N always:Y
projectsettings_list_assets            free      undo:N scene:N always:Y
projectsettings_set_property           APPROVAL  undo:N scene:N always:Y
reflection_find_subclasses             free      undo:N scene:N always:Y
reflection_find_types_with_attribute   free      undo:N scene:N always:Y
reflection_get_attributes              free      undo:N scene:N always:Y
reflection_get_fields                  free      undo:N scene:N always:Y
reflection_get_methods                 free      undo:N scene:N always:Y
reflection_get_properties              free      undo:N scene:N always:Y
reflection_get_type_info               free      undo:N scene:N always:Y
reflection_list_types                  free      undo:N scene:N always:Y
renderpipeline_add_renderer_feature    APPROVAL  undo:N scene:N always:Y  effect:MutatesAdditively
renderpipeline_get_info                free      undo:N scene:N always:Y
renderpipeline_list_renderer_features  free      undo:N scene:N always:Y
renderpipeline_remove_renderer_feature APPROVAL  undo:N scene:N always:Y
renderpipeline_set                     APPROVAL  undo:N scene:N always:Y
renderpipeline_set_renderer_feature_enabled APPROVAL  undo:N scene:N always:Y
runtime_get_member                     free      undo:N scene:N always:Y
runtime_invoke_method                  APPROVAL  undo:N scene:N always:N
scene_create                           APPROVAL  undo:N scene:N always:Y  effect:MutatesAdditively
scene_get_active                       free      undo:N scene:N always:Y
scene_get_hierarchy                    free      undo:N scene:N always:Y
scene_lint                             free      undo:N scene:N always:Y
scene_list_all                         free      undo:N scene:N always:Y
scene_list_build                       free      undo:N scene:N always:Y
scene_move_game_object                 APPROVAL  undo:Y scene:N always:Y
scene_open                             APPROVAL  undo:N scene:N always:Y
scene_save                             APPROVAL  undo:N scene:N always:Y
scene_semantic_diff                    free      undo:N scene:N always:Y
scene_set_active                       APPROVAL  undo:N scene:N always:Y
scene_unload                           APPROVAL  undo:N scene:N always:Y
sceneview_align_to_camera              free      undo:N scene:N always:Y
sceneview_frame                        free      undo:N scene:N always:Y
sceneview_look_at                      free      undo:N scene:N always:Y
screenshot_camera                      free      undo:N scene:N always:Y
screenshot_editor                      free      undo:N scene:N always:Y
screenshot_filmstrip                   free      undo:N scene:N always:Y
screenshot_game_view                   free      undo:N scene:N always:Y
screenshot_image                       free      undo:N scene:N always:Y
screenshot_material                    free      undo:N scene:N always:Y
screenshot_model_six_views             free      undo:N scene:N always:Y
screenshot_save_to_file                APPROVAL  undo:N scene:N always:Y
screenshot_scene_view                  free      undo:N scene:N always:Y
script_append                          APPROVAL  undo:N scene:N always:Y  effect:MutatesAdditively
script_check_deprecations              free      undo:N scene:N always:Y
script_compile_check                   free      undo:N scene:N always:Y
script_create                          APPROVAL  undo:N scene:N always:Y  effect:MutatesAdditively
script_create_from_template            APPROVAL  undo:N scene:N always:Y  effect:MutatesAdditively
script_evaluate                        APPROVAL  undo:N scene:N always:N
script_find_by_type                    free      undo:N scene:N always:Y
script_find_in_file                    free      undo:N scene:N always:Y
script_find_symbol                     free      undo:N scene:N always:Y
script_get_compile_errors              free      undo:N scene:N always:Y
script_list                            free      undo:N scene:N always:Y
script_read                            free      undo:N scene:N always:Y
script_replace_text                    APPROVAL  undo:N scene:N always:Y
script_update                          APPROVAL  undo:N scene:N always:Y
scriptableobject_create                APPROVAL  undo:N scene:N always:Y  effect:MutatesAdditively
scriptableobject_find_by_type          free      undo:N scene:N always:Y
scriptableobject_get                   free      undo:N scene:N always:Y
scriptableobject_list_subclasses       free      undo:N scene:N always:Y
scriptableobject_set_property          APPROVAL  undo:Y scene:N always:Y
search_install                         APPROVAL  undo:N scene:N always:Y
search_install_zip                     APPROVAL  undo:N scene:N always:Y
search_list_releases                   free      undo:N scene:N always:Y
search_search                          free      undo:N scene:N always:Y
settings_delete_pref                   APPROVAL  undo:N scene:N always:Y
settings_get_graphics                  free      undo:N scene:N always:Y
settings_get_pref                      free      undo:N scene:N always:Y
settings_get_quality                   free      undo:N scene:N always:Y
settings_get_time                      free      undo:N scene:N always:Y
settings_set_graphics_pipeline         APPROVAL  undo:N scene:N always:Y
settings_set_pref                      APPROVAL  undo:N scene:N always:Y
settings_set_quality_level             APPROVAL  undo:N scene:N always:Y
settings_set_quality_level_values      APPROVAL  undo:N scene:N always:Y
settings_set_time                      APPROVAL  undo:N scene:N always:Y
shader_create                          APPROVAL  undo:N scene:N always:Y  effect:MutatesAdditively
shader_find_materials                  free      undo:N scene:N always:Y
shader_get_errors                      free      undo:N scene:N always:Y
shader_get_info                        free      undo:N scene:N always:Y
shader_update                          APPROVAL  undo:N scene:N always:Y
aiskills_create                        APPROVAL  undo:N scene:N always:Y
aiskills_delete                        APPROVAL  undo:N scene:N always:Y
aiskills_list                          free      undo:N scene:N always:Y
aiskills_read                          free      undo:N scene:N always:Y
aiskills_update                        APPROVAL  undo:N scene:N always:Y
sortinglayer_create                    APPROVAL  undo:N scene:N always:Y  effect:MutatesAdditively
sortinglayer_list                      free      undo:N scene:N always:Y
sortinglayer_remove                    APPROVAL  undo:N scene:N always:Y
splines_add_knot                       APPROVAL  undo:Y scene:Y always:Y
splines_close                          APPROVAL  undo:Y scene:Y always:Y
splines_create_container               APPROVAL  undo:Y scene:Y always:Y
splines_evaluate                       free      undo:N scene:N always:Y
splines_get_info                       free      undo:N scene:N always:Y
splines_insert_knot                    APPROVAL  undo:Y scene:Y always:Y
splines_remove_knot                    APPROVAL  undo:Y scene:Y always:Y  effect:Mutates
splines_set_tangent                    APPROVAL  undo:Y scene:Y always:Y
sprite_get_import_settings             free      undo:N scene:N always:Y
sprite_get_platform_settings           free      undo:N scene:N always:Y
sprite_set_import_settings             APPROVAL  undo:N scene:N always:Y
sprite_set_platform_settings           APPROVAL  undo:N scene:N always:Y
tag_create                             APPROVAL  undo:N scene:N always:Y  effect:MutatesAdditively
tag_remove                             APPROVAL  undo:N scene:N always:Y
terrain_add_detail                     APPROVAL  undo:N scene:N always:Y  effect:MutatesAdditively
terrain_add_layer                      APPROVAL  undo:N scene:N always:Y  effect:MutatesAdditively
terrain_create                         APPROVAL  undo:N scene:Y always:Y  effect:MutatesAdditively
terrain_get_info                       free      undo:N scene:N always:Y
terrain_paint_by_rules                 APPROVAL  undo:N scene:N always:Y
terrain_paint_details_by_rules         APPROVAL  undo:N scene:N always:Y
terrain_sample_height                  free      undo:N scene:N always:Y
terrain_scatter_trees                  APPROVAL  undo:N scene:N always:Y
terrain_set_heights                    APPROVAL  undo:N scene:N always:Y
test_cancel_run                        free      undo:N scene:N always:Y  effect:Mutates
test_count                             free      undo:N scene:N always:Y
test_get_coverage_summary              free      undo:N scene:N always:Y
test_get_results                       free      undo:N scene:N always:Y
test_list                              free      undo:N scene:N always:Y
test_run_all                           APPROVAL  undo:N scene:N always:Y
test_run_by_name                       APPROVAL  undo:N scene:N always:Y
textmeshpro_create_text                APPROVAL  undo:Y scene:Y always:Y
textmeshpro_list_font_assets           free      undo:N scene:N always:Y
textmeshpro_set_font_asset             APPROVAL  undo:Y scene:Y always:Y
textmeshpro_set_style                  APPROVAL  undo:Y scene:Y always:Y
textmeshpro_set_text                   APPROVAL  undo:Y scene:Y always:Y
texture_get_info                       free      undo:N scene:N always:Y
tilemap_box_fill                       APPROVAL  undo:Y scene:Y always:Y
tilemap_clear                          APPROVAL  undo:Y scene:Y always:Y  effect:Mutates
tilemap_create                         APPROVAL  undo:Y scene:Y always:Y
tilemap_create_tile_asset              APPROVAL  undo:N scene:N always:Y  effect:MutatesAdditively
tilemap_get_tile                       free      undo:N scene:N always:Y
tilemap_get_tiles                      free      undo:N scene:N always:Y
tilemap_get_used_bounds                free      undo:N scene:N always:Y
tilemap_set_tile                       APPROVAL  undo:Y scene:Y always:Y
tilemap_set_tiles                      APPROVAL  undo:Y scene:Y always:Y  effect:Mutates
timeline_add_clip                      APPROVAL  undo:N scene:N always:Y  effect:MutatesAdditively
timeline_add_track                     APPROVAL  undo:N scene:N always:Y  effect:MutatesAdditively
timeline_create                        APPROVAL  undo:N scene:N always:Y  effect:MutatesAdditively
timeline_get_structure                 free      undo:N scene:N always:Y
timeline_list_directors                free      undo:N scene:N always:Y
timeline_pause                         APPROVAL  undo:N scene:N always:Y
timeline_play                          APPROVAL  undo:N scene:N always:Y
timeline_remove_clip                   APPROVAL  undo:N scene:N always:Y
timeline_remove_track                  APPROVAL  undo:N scene:N always:Y
timeline_scrub                         APPROVAL  undo:N scene:N always:Y
timeline_set_binding                   APPROVAL  undo:Y scene:Y always:Y
timeline_set_clip                      APPROVAL  undo:N scene:N always:Y
timeline_stop                          APPROVAL  undo:N scene:N always:Y
transform_get                          free      undo:N scene:N always:Y
transform_get_children                 free      undo:N scene:N always:Y
transform_look_at                      APPROVAL  undo:Y scene:Y always:Y
transform_place_on_surface             APPROVAL  undo:Y scene:Y always:Y
transform_set                          APPROVAL  undo:Y scene:Y always:Y
transform_set_sibling_index            APPROVAL  undo:N scene:N always:Y
uitoolkit_add_document                 APPROVAL  undo:N scene:Y always:Y  effect:MutatesAdditively
uitoolkit_create                       APPROVAL  undo:N scene:N always:Y  effect:MutatesAdditively
uitoolkit_create_panel_settings        APPROVAL  undo:N scene:N always:Y  effect:MutatesAdditively
uitoolkit_get_uss                      free      undo:N scene:N always:Y
uitoolkit_get_uxml_structure           free      undo:N scene:N always:Y
uitoolkit_list_assets                  free      undo:N scene:N always:Y
uitoolkit_query_live                   free      undo:N scene:N always:Y
uitoolkit_query_tree                   free      undo:N scene:N always:Y
uitoolkit_update                       APPROVAL  undo:N scene:N always:Y
versioncontrol_add                     APPROVAL  undo:N scene:N always:Y
versioncontrol_checkout                APPROVAL  undo:N scene:N always:Y
versioncontrol_delete                  APPROVAL  undo:N scene:N always:Y
versioncontrol_get_asset_info          free      undo:N scene:N always:Y
versioncontrol_get_changes             free      undo:N scene:N always:Y
versioncontrol_get_latest              APPROVAL  undo:N scene:N always:Y
versioncontrol_get_status              free      undo:N scene:N always:Y
versioncontrol_lock                    APPROVAL  undo:N scene:N always:Y
versioncontrol_revert                  APPROVAL  undo:N scene:N always:Y
versioncontrol_submit                  APPROVAL  undo:N scene:N always:Y
vfx_control                            free      undo:N scene:N always:Y  effect:Mutates
vfx_get_asset_info                     free      undo:N scene:N always:Y
vfx_get_component                      free      undo:N scene:N always:Y
vfx_list_components                    free      undo:N scene:N always:Y
vfx_reset_property                     APPROVAL  undo:Y scene:Y always:Y
vfx_set_property                       APPROVAL  undo:Y scene:Y always:Y
volume_add_override                    APPROVAL  undo:N scene:N always:Y  effect:MutatesAdditively
volume_create                          APPROVAL  undo:Y scene:Y always:Y
volume_create_profile                  APPROVAL  undo:N scene:N always:Y  effect:MutatesAdditively
volume_list_available_overrides        free      undo:N scene:N always:Y
volume_list_overrides                  free      undo:N scene:N always:Y
volume_remove_override                 APPROVAL  undo:N scene:N always:Y
volume_set_override_property           APPROVAL  undo:N scene:N always:Y
web_download                           APPROVAL  undo:N scene:N always:Y
web_open_url                           APPROVAL  undo:N scene:N always:Y
web_unzip                              APPROVAL  undo:N scene:N always:Y
";
    }
}
