namespace AiChat.Services;

public record ConnectorTemplate(string Name, string BaseUrl, string Json);

/// <summary>Ready-made connector profiles the user can start from and edit.</summary>
public static class ConnectorTemplates
{
    /// <summary>One ElevenLabs API with a "Mode" menu (music, speech, sound effects, transcription, voice isolation). Offered in the provider presets.</summary>
    public const string ElevenLabsJson = """
{
  "kind": "audio",
  "_help": "ElevenLabs: choose the mode, then fill the options below.",
  "auth": {
    "type": "header",
    "name": "xi-api-key"
  },
  "modes": [
    {
      "id": "Music",
      "kind": "audio",
      "_help": "ElevenLabs Music: describe the song you want (style, mood, instruments, lyrics ideas). Pick the model in the model menu (music_v1, music_v2, music_v2_5). Generation can take a minute. Music needs a paid plan.",
      "models": {
        "static": [
          "music_v1",
          "music_v2",
          "music_v2_5"
        ]
      },
      "inputs": [
        {
          "id": "mus_len",
          "label": "Length in milliseconds (3000-600000, empty = let the model decide)",
          "type": "text",
          "default": "30000"
        },
        {
          "id": "mus_instr",
          "label": "Instrumental only",
          "type": "bool",
          "default": "false"
        }
      ],
      "request": {
        "method": "POST",
        "path": "/v1/music",
        "query": {
          "output_format": "mp3_44100_128"
        },
        "body": {
          "prompt": "{{prompt}}",
          "model_id": "{{model}}",
          "music_length_ms": "{{input.mus_len}}",
          "force_instrumental": "{{input.mus_instr}}"
        }
      },
      "response": {
        "type": "binary",
        "mime": "audio/mpeg"
      }
    },
    {
      "id": "Text to speech",
      "kind": "audio",
      "_help": "ElevenLabs text to speech. The message is the text to read. Pick the model in the model menu and the voice in the Voice menu (both are loaded from your account when you save or press the fetch button).",
      "models": {
        "path": "/v1/models",
        "method": "GET",
        "list": "$[*].model_id",
        "fallback": [
          "eleven_multilingual_v2",
          "eleven_flash_v2_5",
          "eleven_turbo_v2_5",
          "eleven_v3"
        ]
      },
      "inputs": [
        {
          "id": "tts_voice",
          "label": "Voice",
          "type": "select",
          "default": "21m00Tcm4TlvDq8ikWAM",
          "optionsFrom": {
            "path": "/v1/voices",
            "method": "GET",
            "list": "$.voices[*].voice_id",
            "labels": "$.voices[*].name"
          }
        },
        {
          "id": "tts_lang",
          "label": "Language code (e.g. en, fa; empty = auto)",
          "type": "text",
          "default": ""
        },
        {
          "id": "tts_stability",
          "label": "Stability (0-1)",
          "type": "number",
          "default": "0.5",
          "min": 0,
          "max": 1,
          "step": 0.05
        },
        {
          "id": "tts_similarity",
          "label": "Similarity (0-1)",
          "type": "number",
          "default": "0.75",
          "min": 0,
          "max": 1,
          "step": 0.05
        },
        {
          "id": "tts_style",
          "label": "Style exaggeration (0-1)",
          "type": "number",
          "default": "0",
          "min": 0,
          "max": 1,
          "step": 0.05
        },
        {
          "id": "tts_speed",
          "label": "Speed (0.7-1.2)",
          "type": "number",
          "default": "1",
          "min": 0.7,
          "max": 1.2,
          "step": 0.05
        }
      ],
      "request": {
        "method": "POST",
        "path": "/v1/text-to-speech/{{input.tts_voice}}",
        "query": {
          "output_format": "mp3_44100_128"
        },
        "body": {
          "text": "{{prompt}}",
          "model_id": "{{model}}",
          "language_code": "{{input.tts_lang}}",
          "voice_settings": {
            "stability": "{{input.tts_stability}}",
            "similarity_boost": "{{input.tts_similarity}}",
            "style": "{{input.tts_style}}",
            "speed": "{{input.tts_speed}}"
          }
        }
      },
      "response": {
        "type": "binary",
        "mime": "audio/mpeg"
      }
    },
    {
      "id": "Sound effects",
      "kind": "audio",
      "_help": "ElevenLabs sound effects: describe a sound (for example: heavy rain on a tin roof). Models: eleven_text_to_sound_v2 / v3.",
      "models": {
        "static": [
          "eleven_text_to_sound_v2",
          "eleven_text_to_sound_v3"
        ]
      },
      "inputs": [
        {
          "id": "sfx_dur",
          "label": "Duration in seconds (0.5-30, empty = automatic)",
          "type": "text",
          "default": ""
        },
        {
          "id": "sfx_infl",
          "label": "Prompt influence (0-1)",
          "type": "number",
          "default": "0.3",
          "min": 0,
          "max": 1,
          "step": 0.05
        },
        {
          "id": "sfx_loop",
          "label": "Seamless loop",
          "type": "bool",
          "default": "false"
        }
      ],
      "request": {
        "method": "POST",
        "path": "/v1/sound-generation",
        "query": {
          "output_format": "mp3_44100_128"
        },
        "body": {
          "text": "{{prompt}}",
          "model_id": "{{model}}",
          "duration_seconds": "{{input.sfx_dur}}",
          "prompt_influence": "{{input.sfx_infl}}",
          "loop": "{{input.sfx_loop}}"
        }
      },
      "response": {
        "type": "binary",
        "mime": "audio/mpeg"
      }
    },
    {
      "id": "Speech to text",
      "kind": "file",
      "allowEmptyPrompt": true,
      "_help": "ElevenLabs speech to text (Scribe): attach an audio or video file. The transcript comes back as text. Pick scribe_v1 or scribe_v2 in the model menu.",
      "models": {
        "static": [
          "scribe_v2",
          "scribe_v1"
        ]
      },
      "inputs": [
        {
          "id": "stt_lang",
          "label": "Language code (empty = detect automatically)",
          "type": "text",
          "default": ""
        },
        {
          "id": "stt_diarize",
          "label": "Mark who is speaking",
          "type": "bool",
          "default": "false"
        },
        {
          "id": "stt_events",
          "label": "Tag sounds (laughter, music...)",
          "type": "bool",
          "default": "true"
        }
      ],
      "request": {
        "method": "POST",
        "path": "/v1/speech-to-text",
        "bodyType": "multipart",
        "body": {
          "model_id": "{{model}}",
          "file": {
            "file": "{{file1_base64}}",
            "mime": "{{file1_mime}}",
            "filename": "{{file1_name}}"
          },
          "language_code": "{{input.stt_lang}}",
          "diarize": "{{input.stt_diarize}}",
          "tag_audio_events": "{{input.stt_events}}"
        }
      },
      "response": {
        "type": "json",
        "text": "$.text"
      }
    },
    {
      "id": "Voice isolator (remove noise)",
      "kind": "audio",
      "allowEmptyPrompt": true,
      "_help": "ElevenLabs voice isolator: attach an audio file; you get back the clean voice without background noise or music.",
      "models": {
        "static": []
      },
      "request": {
        "method": "POST",
        "path": "/v1/audio-isolation",
        "bodyType": "multipart",
        "body": {
          "audio": {
            "file": "{{file1_base64}}",
            "mime": "{{file1_mime}}",
            "filename": "{{file1_name}}"
          }
        }
      },
      "response": {
        "type": "binary",
        "mime": "audio/mpeg"
      }
    }
  ]
}
""";

    /// <summary>One local Fooocus-API with a "Mode" menu (text to image, image prompt, upscale, inpaint...). Offered in the provider presets.</summary>
    public const string FooocusJson = """
{
  "kind": "image",
  "_help": "Fooocus-API: choose the mode, then fill the options below.",
  "auth": {
    "type": "header",
    "name": "X-API-KEY"
  },
  "models": {
    "path": "/v1/engines/all-models",
    "method": "GET",
    "list": "$.model_filenames[*]"
  },
  "modes": [
    {
      "id": "Text to Image",
      "kind": "image",
      "_help": "Text to image. Optional LoRA.",
      "inputs": [
        {
          "id": "seed",
          "label": "Seed (-1 = random)",
          "type": "number",
          "default": "-1"
        },
        {
          "id": "aspect",
          "label": "Aspect ratio",
          "type": "select",
          "options": [
            "704*1408",
            "768*1344",
            "832*1216",
            "896*1152",
            "1024*1024",
            "1152*896",
            "1216*832",
            "1344*768",
            "1408*704"
          ],
          "default": "1152*896"
        },
        {
          "id": "performance",
          "label": "Performance",
          "type": "select",
          "options": [
            "Speed",
            "Quality",
            "Extreme Speed"
          ],
          "default": "Speed"
        },
        {
          "id": "negative",
          "label": "Negative prompt",
          "type": "text",
          "default": ""
        },
        {
          "id": "lora",
          "label": "LoRA file name (optional)",
          "type": "text",
          "default": ""
        },
        {
          "id": "lora_weight",
          "label": "LoRA weight (-2 to 2)",
          "type": "number",
          "default": "0.8"
        }
      ],
      "request": {
        "method": "POST",
        "path": "/v1/generation/text-to-image",
        "body": {
          "prompt": "{{prompt}}",
          "negative_prompt": "{{input.negative}}",
          "style_selections": [
            "Fooocus V2",
            "Fooocus Enhance",
            "Fooocus Sharp"
          ],
          "performance_selection": "{{input.performance}}",
          "aspect_ratios_selection": "{{input.aspect}}",
          "image_number": 1,
          "image_seed": "{{input.seed}}",
          "sharpness": 2,
          "guidance_scale": 4,
          "base_model_name": "{{model}}",
          "refiner_model_name": "None",
          "refiner_switch": 0.5,
          "save_meta": true,
          "save_extension": "png",
          "require_base64": true,
          "async_process": true,
          "loras": [
            {
              "$if": "{{input.lora}}",
              "enabled": true,
              "model_name": "{{input.lora}}",
              "weight": "{{input.lora_weight}}"
            }
          ]
        }
      },
      "job": {
        "id": "$.job_id",
        "cancel": {
          "method": "POST",
          "path": "/v1/generation/stop"
        },
        "poll": {
          "method": "GET",
          "path": "/v1/generation/query-job",
          "query": {
            "job_id": "{{job}}",
            "require_step_preview": "false"
          },
          "intervalSec": 1,
          "timeoutSec": 1800,
          "statusPath": "$.job_stage",
          "done": [
            "success"
          ],
          "failed": [
            "error"
          ],
          "errorPath": "$.job_status",
          "progressPath": "$.job_progress",
          "progressMax": 100
        },
        "response": {
          "seeds": "$.job_result[*].seed",
          "results": [
            {
              "from": "$.job_result[*].base64",
              "as": "base64",
              "mime": "image/png"
            }
          ]
        }
      }
    },
    {
      "id": "Image Prompt / Face Swap",
      "kind": "image",
      "_help": "Attach 1 or 2 reference images and write a prompt.",
      "inputs": [
        {
          "id": "seed",
          "label": "Seed (-1 = random)",
          "type": "number",
          "default": "-1"
        },
        {
          "id": "cn_type",
          "label": "Image use",
          "type": "select",
          "options": [
            "ImagePrompt",
            "FaceSwap",
            "PyraCanny",
            "CPDS"
          ],
          "default": "ImagePrompt"
        },
        {
          "id": "cn_weight",
          "label": "Image weight (0-2)",
          "type": "number",
          "default": "0.6"
        },
        {
          "id": "cn_stop",
          "label": "Stop at (0-1)",
          "type": "number",
          "default": "0.5"
        },
        {
          "id": "aspect",
          "label": "Aspect ratio",
          "type": "select",
          "options": [
            "704*1408",
            "768*1344",
            "832*1216",
            "896*1152",
            "1024*1024",
            "1152*896",
            "1216*832",
            "1344*768",
            "1408*704"
          ],
          "default": "1152*896"
        },
        {
          "id": "performance",
          "label": "Performance",
          "type": "select",
          "options": [
            "Speed",
            "Quality",
            "Extreme Speed"
          ],
          "default": "Speed"
        },
        {
          "id": "negative",
          "label": "Negative prompt",
          "type": "text",
          "default": ""
        },
        {
          "id": "lora",
          "label": "LoRA file name (optional)",
          "type": "text",
          "default": ""
        },
        {
          "id": "lora_weight",
          "label": "LoRA weight (-2 to 2)",
          "type": "number",
          "default": "0.8"
        }
      ],
      "request": {
        "method": "POST",
        "path": "/v2/generation/image-prompt",
        "body": {
          "prompt": "{{prompt}}",
          "negative_prompt": "{{input.negative}}",
          "style_selections": [
            "Fooocus V2",
            "Fooocus Enhance",
            "Fooocus Sharp"
          ],
          "performance_selection": "{{input.performance}}",
          "aspect_ratios_selection": "{{input.aspect}}",
          "image_number": 1,
          "image_seed": "{{input.seed}}",
          "sharpness": 2,
          "guidance_scale": 4,
          "base_model_name": "{{model}}",
          "refiner_model_name": "None",
          "refiner_switch": 0.5,
          "save_meta": true,
          "save_extension": "png",
          "require_base64": true,
          "async_process": true,
          "image_prompts": [
            {
              "cn_img": "{{image1_base64}}",
              "cn_type": "{{input.cn_type}}",
              "cn_weight": "{{input.cn_weight}}",
              "cn_stop": "{{input.cn_stop}}"
            },
            {
              "$if": "{{image2_base64}}",
              "cn_img": "{{image2_base64}}",
              "cn_type": "{{input.cn_type}}",
              "cn_weight": "{{input.cn_weight}}",
              "cn_stop": "{{input.cn_stop}}"
            }
          ],
          "loras": [
            {
              "$if": "{{input.lora}}",
              "enabled": true,
              "model_name": "{{input.lora}}",
              "weight": "{{input.lora_weight}}"
            }
          ]
        }
      },
      "job": {
        "id": "$.job_id",
        "cancel": {
          "method": "POST",
          "path": "/v1/generation/stop"
        },
        "poll": {
          "method": "GET",
          "path": "/v1/generation/query-job",
          "query": {
            "job_id": "{{job}}",
            "require_step_preview": "false"
          },
          "intervalSec": 1,
          "timeoutSec": 1800,
          "statusPath": "$.job_stage",
          "done": [
            "success"
          ],
          "failed": [
            "error"
          ],
          "errorPath": "$.job_status",
          "progressPath": "$.job_progress",
          "progressMax": 100
        },
        "response": {
          "seeds": "$.job_result[*].seed",
          "results": [
            {
              "from": "$.job_result[*].base64",
              "as": "base64",
              "mime": "image/png"
            }
          ]
        }
      }
    },
    {
      "id": "Upscale / Vary",
      "kind": "image",
      "_help": "Attach ONE image. Vary: the message can describe the image (optional).",
      "allowEmptyPrompt": true,
      "inputs": [
        {
          "id": "seed",
          "label": "Seed (-1 = random)",
          "type": "number",
          "default": "-1"
        },
        {
          "id": "method",
          "label": "Method",
          "type": "select",
          "options": [
            "Upscale (2x)",
            "Upscale (1.5x)",
            "Upscale (Fast 2x)",
            "Upscale (Custom)",
            "Vary (Subtle)",
            "Vary (Strong)"
          ],
          "default": "Upscale (2x)"
        },
        {
          "id": "custom_scale",
          "label": "Custom upscale factor (1.0-5.0)",
          "type": "number",
          "default": ""
        },
        {
          "id": "performance",
          "label": "Performance",
          "type": "select",
          "options": [
            "Speed",
            "Quality",
            "Extreme Speed"
          ],
          "default": "Speed"
        },
        {
          "id": "negative",
          "label": "Negative prompt",
          "type": "text",
          "default": ""
        }
      ],
      "request": {
        "method": "POST",
        "path": "/v2/generation/image-upscale-vary",
        "body": {
          "prompt": "{{prompt}}",
          "negative_prompt": "{{input.negative}}",
          "style_selections": [],
          "performance_selection": "{{input.performance}}",
          "image_number": 1,
          "image_seed": "{{input.seed}}",
          "sharpness": 2,
          "guidance_scale": 4,
          "base_model_name": "{{model}}",
          "refiner_model_name": "None",
          "refiner_switch": 0.5,
          "save_meta": true,
          "save_extension": "png",
          "require_base64": true,
          "async_process": true,
          "input_image": "{{image1_base64}}",
          "uov_method": "{{input.method}}",
          "upscale_value": "{{input.custom_scale}}"
        }
      },
      "job": {
        "id": "$.job_id",
        "cancel": {
          "method": "POST",
          "path": "/v1/generation/stop"
        },
        "poll": {
          "method": "GET",
          "path": "/v1/generation/query-job",
          "query": {
            "job_id": "{{job}}",
            "require_step_preview": "false"
          },
          "intervalSec": 1,
          "timeoutSec": 1800,
          "statusPath": "$.job_stage",
          "done": [
            "success"
          ],
          "failed": [
            "error"
          ],
          "errorPath": "$.job_status",
          "progressPath": "$.job_progress",
          "progressMax": 100
        },
        "response": {
          "seeds": "$.job_result[*].seed",
          "results": [
            {
              "from": "$.job_result[*].base64",
              "as": "base64",
              "mime": "image/png"
            }
          ]
        }
      }
    },
    {
      "id": "Inpaint",
      "kind": "image",
      "_help": "Attach TWO images: first the original, second the mask (same size; WHITE = area to change, BLACK = keep). The message describes what should appear.",
      "inputs": [
        {
          "id": "seed",
          "label": "Seed (-1 = random)",
          "type": "number",
          "default": "-1"
        },
        {
          "id": "performance",
          "label": "Performance",
          "type": "select",
          "options": [
            "Speed",
            "Quality",
            "Extreme Speed"
          ],
          "default": "Speed"
        },
        {
          "id": "negative",
          "label": "Negative prompt",
          "type": "text",
          "default": ""
        },
        {
          "id": "aspect",
          "label": "Aspect ratio",
          "type": "select",
          "options": [
            "704*1408",
            "768*1344",
            "832*1216",
            "896*1152",
            "1024*1024",
            "1152*896",
            "1216*832",
            "1344*768",
            "1408*704"
          ],
          "default": "1152*896"
        }
      ],
      "request": {
        "method": "POST",
        "path": "/v2/generation/image-inpaint-outpaint",
        "body": {
          "prompt": "",
          "negative_prompt": "{{input.negative}}",
          "style_selections": [
            "Fooocus V2",
            "Fooocus Enhance",
            "Fooocus Sharp"
          ],
          "performance_selection": "{{input.performance}}",
          "aspect_ratios_selection": "{{input.aspect}}",
          "image_number": 1,
          "image_seed": "{{input.seed}}",
          "sharpness": 2,
          "guidance_scale": 4,
          "base_model_name": "{{model}}",
          "refiner_model_name": "None",
          "refiner_switch": 0.5,
          "save_meta": true,
          "save_extension": "png",
          "require_base64": true,
          "async_process": true,
          "input_image": "{{image1_base64}}",
          "input_mask": "{{image2_base64}}",
          "inpaint_additional_prompt": "{{prompt}}"
        }
      },
      "job": {
        "id": "$.job_id",
        "cancel": {
          "method": "POST",
          "path": "/v1/generation/stop"
        },
        "poll": {
          "method": "GET",
          "path": "/v1/generation/query-job",
          "query": {
            "job_id": "{{job}}",
            "require_step_preview": "false"
          },
          "intervalSec": 1,
          "timeoutSec": 1800,
          "statusPath": "$.job_stage",
          "done": [
            "success"
          ],
          "failed": [
            "error"
          ],
          "errorPath": "$.job_status",
          "progressPath": "$.job_progress",
          "progressMax": 100
        },
        "response": {
          "seeds": "$.job_result[*].seed",
          "results": [
            {
              "from": "$.job_result[*].base64",
              "as": "base64",
              "mime": "image/png"
            }
          ]
        }
      }
    },
    {
      "id": "Outpaint",
      "kind": "image",
      "_help": "Attach ONE image. The message (optional) describes the new area.",
      "allowEmptyPrompt": true,
      "inputs": [
        {
          "id": "seed",
          "label": "Seed (-1 = random)",
          "type": "number",
          "default": "-1"
        },
        {
          "id": "direction",
          "label": "Direction",
          "type": "select",
          "options": [
            "Left",
            "Right",
            "Top",
            "Bottom"
          ],
          "default": "Left"
        },
        {
          "id": "performance",
          "label": "Performance",
          "type": "select",
          "options": [
            "Speed",
            "Quality",
            "Extreme Speed"
          ],
          "default": "Speed"
        },
        {
          "id": "negative",
          "label": "Negative prompt",
          "type": "text",
          "default": ""
        },
        {
          "id": "aspect",
          "label": "Aspect ratio",
          "type": "select",
          "options": [
            "704*1408",
            "768*1344",
            "832*1216",
            "896*1152",
            "1024*1024",
            "1152*896",
            "1216*832",
            "1344*768",
            "1408*704"
          ],
          "default": "1152*896"
        }
      ],
      "request": {
        "method": "POST",
        "path": "/v2/generation/image-inpaint-outpaint",
        "body": {
          "prompt": "",
          "negative_prompt": "{{input.negative}}",
          "style_selections": [
            "Fooocus V2",
            "Fooocus Enhance",
            "Fooocus Sharp"
          ],
          "performance_selection": "{{input.performance}}",
          "aspect_ratios_selection": "{{input.aspect}}",
          "image_number": 1,
          "image_seed": "{{input.seed}}",
          "sharpness": 2,
          "guidance_scale": 4,
          "base_model_name": "{{model}}",
          "refiner_model_name": "None",
          "refiner_switch": 0.5,
          "save_meta": true,
          "save_extension": "png",
          "require_base64": true,
          "async_process": true,
          "input_image": "{{image1_base64}}",
          "outpaint_selections": [
            "{{input.direction}}"
          ],
          "outpaint_distance_left": -1,
          "outpaint_distance_right": -1,
          "outpaint_distance_top": -1,
          "outpaint_distance_bottom": -1,
          "inpaint_additional_prompt": "{{prompt}}"
        }
      },
      "job": {
        "id": "$.job_id",
        "cancel": {
          "method": "POST",
          "path": "/v1/generation/stop"
        },
        "poll": {
          "method": "GET",
          "path": "/v1/generation/query-job",
          "query": {
            "job_id": "{{job}}",
            "require_step_preview": "false"
          },
          "intervalSec": 1,
          "timeoutSec": 1800,
          "statusPath": "$.job_stage",
          "done": [
            "success"
          ],
          "failed": [
            "error"
          ],
          "errorPath": "$.job_status",
          "progressPath": "$.job_progress",
          "progressMax": 100
        },
        "response": {
          "seeds": "$.job_result[*].seed",
          "results": [
            {
              "from": "$.job_result[*].base64",
              "as": "base64",
              "mime": "image/png"
            }
          ]
        }
      }
    },
    {
      "id": "Describe image",
      "kind": "text",
      "_help": "Attach ONE image; the reply is a text description (a prompt you can reuse).",
      "allowEmptyPrompt": true,
      "inputs": [
        {
          "id": "type",
          "label": "Image type",
          "type": "select",
          "options": [
            "Photo",
            "Anime"
          ],
          "default": "Photo"
        }
      ],
      "request": {
        "method": "POST",
        "path": "/v1/tools/describe-image",
        "body": {
          "image": {
            "file": "{{image1_base64}}",
            "mime": "{{image1_mime}}",
            "filename": "image.png"
          }
        },
        "query": {
          "type": "{{input.type}}"
        },
        "bodyType": "multipart"
      },
      "response": {
        "type": "json",
        "text": "$.describe"
      }
    }
  ]
}
""";

    /// <summary>One Viggle API with a "Mode" menu (image, video, 3D...). Offered in the provider presets, not in the template list.</summary>
    public const string ViggleJson = """
{
  "kind": "file",
  "_help": "Viggle: choose the mode, then fill the options below.",
  "auth": {
    "type": "bearer"
  },
  "modes": [
    {
      "id": "Image",
      "kind": "image",
      "_help": "Viggle Image: writes 1-6 images from your prompt. Optionally attach up to one reference image to the message. 1K costs 1 credit per image, 2K costs 2. This API has no model list; leave the model empty.",
      "inputs": [
        {
          "id": "img_ratio",
          "label": "Aspect ratio",
          "type": "select",
          "options": [
            "1:1",
            "16:9",
            "9:16",
            "4:3",
            "3:4",
            "3:2",
            "2:3"
          ],
          "default": "1:1"
        },
        {
          "id": "img_res",
          "label": "Resolution",
          "type": "select",
          "options": [
            "1K",
            "2K"
          ],
          "default": "1K"
        },
        {
          "id": "img_n",
          "label": "Number of images (1-6)",
          "type": "number",
          "default": "1"
        }
      ],
      "request": {
        "method": "POST",
        "path": "/images",
        "bodyType": "multipart",
        "body": {
          "prompt": "{{prompt}}",
          "aspect_ratio": "{{input.img_ratio}}",
          "resolution": "{{input.img_res}}",
          "n": "{{input.img_n}}",
          "reference_image": {
            "file": "{{image1_base64}}",
            "mime": "{{image1_mime}}",
            "filename": "reference.png"
          }
        }
      },
      "job": {
        "id": "$.id",
        "poll": {
          "method": "GET",
          "path": "/images/{{job}}",
          "intervalSec": 4,
          "timeoutSec": 600,
          "statusPath": "$.status",
          "done": [
            "ready"
          ],
          "failed": [
            "failed"
          ],
          "errorPath": "$.error.message"
        },
        "response": {
          "type": "json",
          "results": [
            {
              "from": "$.images[*].url",
              "as": "url",
              "mime": "image/png"
            }
          ]
        }
      }
    },
    {
      "id": "Video (H3: text / first frame)",
      "kind": "video",
      "_help": "Viggle H3 video. Write the prompt. Optionally attach one image: it becomes the first frame of the video. Price depends on quality, duration and resolution.",
      "inputs": [
        {
          "id": "h3_quality",
          "label": "Quality",
          "type": "select",
          "options": [
            "low",
            "high",
            "ultrafast"
          ],
          "default": "low"
        },
        {
          "id": "h3_duration",
          "label": "Duration (5-15 s)",
          "type": "number",
          "default": "5"
        },
        {
          "id": "h3_res",
          "label": "Resolution",
          "type": "select",
          "options": [
            "480p",
            "768p",
            "1080p",
            "2k",
            "4k"
          ],
          "default": "768p"
        },
        {
          "id": "h3_ratio",
          "label": "Aspect ratio",
          "type": "select",
          "options": [
            "16:9",
            "9:16",
            "1:1",
            "4:3",
            "3:4",
            "21:9"
          ],
          "default": "16:9"
        },
        {
          "id": "h3_enhance",
          "label": "Enhance (+1 credit per second)",
          "type": "bool",
          "default": "true"
        },
        {
          "id": "h3_watermark",
          "label": "Watermark",
          "type": "bool",
          "default": "false"
        }
      ],
      "request": {
        "method": "POST",
        "path": "/videos",
        "bodyType": "multipart",
        "body": {
          "prompt": "{{prompt}}",
          "quality": "{{input.h3_quality}}",
          "duration_s": "{{input.h3_duration}}",
          "resolution": "{{input.h3_res}}",
          "aspect_ratio": "{{input.h3_ratio}}",
          "enhance": "{{input.h3_enhance}}",
          "watermark": "{{input.h3_watermark}}",
          "first_frame_image": {
            "file": "{{image1_base64}}",
            "mime": "{{image1_mime}}",
            "filename": "first-frame.png"
          }
        }
      },
      "job": {
        "id": "$.id",
        "poll": {
          "method": "GET",
          "path": "/videos/{{job}}",
          "intervalSec": 6,
          "timeoutSec": 1800,
          "statusPath": "$.status",
          "done": [
            "ready"
          ],
          "failed": [
            "failed",
            "cancelled"
          ],
          "errorPath": "$.error.message"
        },
        "response": {
          "type": "json",
          "results": [
            {
              "from": "$.video_url",
              "as": "url",
              "mime": "video/mp4"
            }
          ]
        }
      }
    },
    {
      "id": "Video Remake (motion video + character)",
      "kind": "video",
      "_help": "Viggle Remake: attach a driving video (the motion) AND a character image to the same message; or write a public link to the driving video as the message. The character will perform the motion of the video.",
      "allowEmptyPrompt": true,
      "inputs": [
        {
          "id": "rmk_mode",
          "label": "Enhance mode",
          "type": "select",
          "options": [
            "planner",
            "normal",
            "agent"
          ],
          "default": "planner"
        },
        {
          "id": "rmk_res",
          "label": "Resolution",
          "type": "select",
          "options": [
            "480p",
            "768p",
            "1080p",
            "2k",
            "4k"
          ],
          "default": "768p"
        },
        {
          "id": "rmk_watermark",
          "label": "Watermark",
          "type": "bool",
          "default": "false"
        }
      ],
      "request": {
        "method": "POST",
        "path": "/videos",
        "bodyType": "multipart",
        "body": {
          "driving_video": {
            "file": "{{video1_base64}}",
            "mime": "{{video1_mime}}",
            "filename": "{{video1_name}}"
          },
          "driving_video_url": "{{prompt|http}}",
          "character_image": {
            "file": "{{image1_base64}}",
            "mime": "{{image1_mime}}",
            "filename": "character.png"
          },
          "enhance_mode": "{{input.rmk_mode}}",
          "resolution": "{{input.rmk_res}}",
          "watermark": "{{input.rmk_watermark}}"
        }
      },
      "job": {
        "id": "$.id",
        "poll": {
          "method": "GET",
          "path": "/videos/{{job}}",
          "intervalSec": 6,
          "timeoutSec": 1800,
          "statusPath": "$.status",
          "done": [
            "ready"
          ],
          "failed": [
            "failed",
            "cancelled"
          ],
          "errorPath": "$.error.message"
        },
        "response": {
          "type": "json",
          "results": [
            {
              "from": "$.video_url",
              "as": "url",
              "mime": "video/mp4"
            }
          ]
        }
      }
    },
    {
      "id": "Video Remix (character + motion)",
      "kind": "video",
      "_help": "Viggle Video Remix: attach a character image AND a motion video to the same message. You can keep the original background, use a solid color, or make it transparent.",
      "allowEmptyPrompt": true,
      "inputs": [
        {
          "id": "rmx_bg",
          "label": "Background",
          "type": "select",
          "options": [
            "original",
            "solid",
            "transparent"
          ],
          "default": "original"
        },
        {
          "id": "rmx_color",
          "label": "Solid color R,G,B (fill only when Background = solid, e.g. 0,255,0)",
          "type": "text",
          "default": ""
        }
      ],
      "request": {
        "method": "POST",
        "path": "/renders",
        "bodyType": "multipart",
        "body": {
          "image": {
            "file": "{{image1_base64}}",
            "mime": "{{image1_mime}}",
            "filename": "character.png"
          },
          "motion_video": {
            "file": "{{video1_base64}}",
            "mime": "{{video1_mime}}",
            "filename": "{{video1_name}}"
          },
          "motion_video_url": "{{prompt|http}}",
          "background_mode": "{{input.rmx_bg}}",
          "bg_color": "{{input.rmx_color}}"
        }
      },
      "job": {
        "id": "$.id",
        "poll": {
          "method": "GET",
          "path": "/videos/{{job}}",
          "intervalSec": 6,
          "timeoutSec": 1800,
          "statusPath": "$.status",
          "done": [
            "ready"
          ],
          "failed": [
            "failed",
            "cancelled"
          ],
          "errorPath": "$.error.message"
        },
        "response": {
          "type": "json",
          "results": [
            {
              "from": "$.video_url",
              "as": "url",
              "mime": "video/mp4"
            }
          ]
        }
      }
    },
    {
      "id": "Video upscale (2x)",
      "kind": "video",
      "_help": "Upscales a video to 2x with FlashVSR. Attach the video (up to 100 MB, 0.5-600 s) or write a public link to it as the message. Costs 1 credit per second of video.",
      "allowEmptyPrompt": true,
      "inputs": [
        {
          "id": "up_watermark",
          "label": "Watermark",
          "type": "bool",
          "default": "false"
        }
      ],
      "request": {
        "method": "POST",
        "path": "/videos/super-resolution",
        "bodyType": "multipart",
        "body": {
          "video": {
            "file": "{{video1_base64}}",
            "mime": "{{video1_mime}}",
            "filename": "{{video1_name}}"
          },
          "video_url": "{{prompt|http}}",
          "watermark": "{{input.up_watermark}}"
        }
      },
      "job": {
        "id": "$.id",
        "poll": {
          "method": "GET",
          "path": "/videos/{{job}}",
          "intervalSec": 6,
          "timeoutSec": 1800,
          "statusPath": "$.status",
          "done": [
            "ready"
          ],
          "failed": [
            "failed",
            "cancelled"
          ],
          "errorPath": "$.error.message"
        },
        "response": {
          "type": "json",
          "results": [
            {
              "from": "$.video_url",
              "as": "url",
              "mime": "video/mp4"
            }
          ]
        }
      }
    },
    {
      "id": "Text → 3D animation",
      "kind": "file",
      "_help": "Describes a movement in words (for example: a person waves hello and bows). Viggle makes a 3D skeleton animation. Flat price: 10 credits. The message is limited to 400 bytes (about 400 English letters).",
      "inputs": [
        {
          "id": "t3d_format",
          "label": "File format",
          "type": "select",
          "options": [
            "fbx",
            "glb"
          ],
          "default": "fbx"
        },
        {
          "id": "t3d_duration",
          "label": "Duration (3-60 s)",
          "type": "number",
          "default": "5"
        },
        {
          "id": "t3d_guidance",
          "label": "Prompt adherence (0-30)",
          "type": "number",
          "default": "5"
        },
        {
          "id": "t3d_smooth",
          "label": "Smooth the motion",
          "type": "bool",
          "default": "true"
        }
      ],
      "request": {
        "method": "POST",
        "path": "/motions",
        "bodyType": "json",
        "body": {
          "text": "{{prompt}}",
          "duration_seconds": "{{input.t3d_duration}}",
          "guidance_scale": "{{input.t3d_guidance}}",
          "smooth": "{{input.t3d_smooth}}"
        }
      },
      "job": {
        "id": "$.id",
        "poll": {
          "method": "GET",
          "path": "/motions/{{job}}/export?download_type={{input.t3d_format}}",
          "intervalSec": 5,
          "timeoutSec": 900,
          "statusPath": "$.status",
          "done": [
            "ready"
          ],
          "failed": [
            "failed",
            "cancelled"
          ],
          "errorPath": "$.error.message"
        },
        "response": {
          "type": "json",
          "results": [
            {
              "from": "$.mixamo_url",
              "as": "url",
              "mime": "application/octet-stream",
              "ext": "{{input.t3d_format}}"
            },
            {
              "from": "$.metahuman_body_url",
              "as": "url",
              "mime": "application/octet-stream",
              "ext": "{{input.t3d_format}}"
            },
            {
              "from": "$.metahuman_url",
              "as": "url",
              "mime": "application/octet-stream",
              "ext": "{{input.t3d_format}}"
            }
          ]
        }
      }
    },
    {
      "id": "Video → 3D animation",
      "kind": "file",
      "_help": "Extracts a 3D skeleton animation (FBX or GLB) from a video. Attach the video file (mp4 / mov / webm) to your message, or write a public direct link to the video as the message. Result: Mixamo, MetaHuman body and MetaHuman full rigs. Costs credits per second of video.",
      "allowEmptyPrompt": true,
      "inputs": [
        {
          "id": "v3d_format",
          "label": "File format",
          "type": "select",
          "options": [
            "fbx",
            "glb"
          ],
          "default": "fbx"
        },
        {
          "id": "v3d_smoothing",
          "label": "Smooth the motion",
          "type": "bool",
          "default": "false"
        },
        {
          "id": "v3d_fps",
          "label": "Frames per second",
          "type": "number",
          "default": "25"
        }
      ],
      "request": {
        "method": "POST",
        "path": "/motions",
        "bodyType": "multipart",
        "body": {
          "motion_video": {
            "file": "{{video1_base64}}",
            "mime": "{{video1_mime}}",
            "filename": "{{video1_name}}"
          },
          "motion_video_url": "{{prompt|http}}",
          "type": "glb",
          "enable_smoothing": "{{input.v3d_smoothing}}",
          "target_fps": "{{input.v3d_fps}}"
        }
      },
      "job": {
        "id": "$.id",
        "poll": {
          "method": "GET",
          "path": "/motions/{{job}}/export?download_type={{input.v3d_format}}",
          "intervalSec": 5,
          "timeoutSec": 900,
          "statusPath": "$.status",
          "done": [
            "ready"
          ],
          "failed": [
            "failed",
            "cancelled"
          ],
          "errorPath": "$.error.message"
        },
        "response": {
          "type": "json",
          "results": [
            {
              "from": "$.mixamo_url",
              "as": "url",
              "mime": "application/octet-stream",
              "ext": "{{input.v3d_format}}"
            },
            {
              "from": "$.metahuman_body_url",
              "as": "url",
              "mime": "application/octet-stream",
              "ext": "{{input.v3d_format}}"
            },
            {
              "from": "$.metahuman_url",
              "as": "url",
              "mime": "application/octet-stream",
              "ext": "{{input.v3d_format}}"
            }
          ]
        }
      }
    },
    {
      "id": "Image → 3D character",
      "kind": "file",
      "_help": "Turns a character image into a rigged 3D Gaussian-splat character (.vsplat). Attach the image to the message. Costs about 25-30 credits.",
      "allowEmptyPrompt": true,
      "inputs": [
        {
          "id": "c3d_joints",
          "label": "Rig",
          "type": "select",
          "options": [
            "body",
            "full",
            "expression"
          ],
          "default": "body"
        },
        {
          "id": "c3d_enhance",
          "label": "Enhance (+5 credits)",
          "type": "bool",
          "default": "true"
        }
      ],
      "request": {
        "method": "POST",
        "path": "/characters",
        "bodyType": "multipart",
        "body": {
          "image": {
            "file": "{{image1_base64}}",
            "mime": "{{image1_mime}}",
            "filename": "character.png"
          },
          "type": "vsplat",
          "joint_set": "{{input.c3d_joints}}",
          "enhance": "{{input.c3d_enhance}}",
          "render_thumbnail": "true"
        }
      },
      "job": {
        "id": "$.id",
        "poll": {
          "method": "GET",
          "path": "/characters/{{job}}/export?download_type=vsplat",
          "intervalSec": 6,
          "timeoutSec": 1800,
          "statusPath": "$.status",
          "done": [
            "ready"
          ],
          "failed": [
            "failed",
            "cancelled"
          ],
          "errorPath": "$.error.message"
        },
        "response": {
          "type": "json",
          "results": [
            {
              "from": "$.vsplat_url",
              "as": "url",
              "mime": "application/octet-stream",
              "ext": "vsplat"
            },
            {
              "from": "$.thumbnail_url",
              "as": "url",
              "mime": "image/png"
            }
          ]
        }
      }
    }
  ]
}
""";

    public static readonly ConnectorTemplate[] All =
    {
        new("Ollama (API بومی، چت)", "http://localhost:11434", """
{
  "kind": "chat",
  "auth": { "type": "none" },
  "_help": "Ollama native chat API (http://localhost:11434). Install Ollama and pull a model first.",
  "models": { "path": "/api/tags", "method": "GET", "list": "$.models[*].name" },
  "request": {
    "method": "POST",
    "path": "/api/chat",
    "body": { "model": "{{model}}", "messages": "{{messages_with_system}}", "stream": true }
  },
  "stream": { "format": "ndjson", "textPath": "$.message.content", "errorPath": "$.error" }
}
"""),
        new("چت با نمایش تفکر مدل (سبک DeepSeek)", "https://api.deepseek.com/v1", """
{
  "kind": "chat",
  "_help": "Chat API that streams a reasoning field (reasoning_content); the model's thinking is shown as a quoted block. Needs an API key.",
  "auth": { "type": "bearer" },
  "models": { "path": "/models", "method": "GET", "list": "$.data[*].id" },
  "request": {
    "method": "POST",
    "path": "/chat/completions",
    "body": { "model": "{{model}}", "messages": "{{messages_with_system}}", "stream": true }
  },
  "stream": {
    "format": "sse",
    "textPath": "$.choices[0].delta.content",
    "reasoningPath": "$.choices[0].delta.reasoning_content",
    "errorPath": "$.error.message"
  }
}
"""),
        new("OpenAI Images (تصویر)", "https://api.openai.com/v1", """
{
  "kind": "image",
  "_help": "OpenAI image generation. Needs an OpenAI API key.",
  "auth": { "type": "bearer" },
  "models": { "static": ["gpt-image-1", "dall-e-3"] },
  "inputs": [
    { "id": "size", "label": "Size", "type": "select", "options": ["1024x1024", "1536x1024", "1024x1536"], "default": "1024x1024" }
  ],
  "request": {
    "method": "POST",
    "path": "/images/generations",
    "body": { "model": "{{model}}", "prompt": "{{prompt}}", "size": "{{input.size}}", "n": 1 }
  },
  "response": {
    "type": "json",
    "results": [
      { "from": "$.data[*].b64_json", "as": "base64", "mime": "image/png" },
      { "from": "$.data[*].url", "as": "url" }
    ]
  }
}
"""),
        new("OpenAI Text-to-Speech (صوت)", "https://api.openai.com/v1", """
{
  "kind": "audio",
  "_help": "Text to speech with OpenAI. Needs an OpenAI API key; the reply is an audio file you can play.",
  "auth": { "type": "bearer" },
  "models": { "static": ["gpt-4o-mini-tts", "tts-1", "tts-1-hd"] },
  "inputs": [
    { "id": "voice", "label": "Voice", "type": "select", "options": ["alloy", "echo", "fable", "onyx", "nova", "shimmer"], "default": "alloy" }
  ],
  "request": {
    "method": "POST",
    "path": "/audio/speech",
    "body": { "model": "{{model}}", "input": "{{prompt}}", "voice": "{{input.voice}}", "response_format": "mp3" }
  },
  "response": { "type": "binary", "mime": "audio/mpeg" }
}
"""),
        new("AUTOMATIC1111 / Forge (تصویر)", "http://127.0.0.1:7860", """
{
  "kind": "image",
  "_help": "Local Stable Diffusion WebUI (start it with the --api option). Models are read from the server.",
  "auth": { "type": "none" },
  "models": { "path": "/sdapi/v1/sd-models", "method": "GET", "list": "$[*].title" },
  "inputs": [
    { "id": "width", "label": "Width", "type": "number", "default": "512" },
    { "id": "height", "label": "Height", "type": "number", "default": "512" },
    { "id": "steps", "label": "Steps", "type": "number", "default": "20" },
    { "id": "negative", "label": "Negative prompt", "type": "text", "default": "" }
  ],
  "request": {
    "method": "POST",
    "path": "/sdapi/v1/txt2img",
    "body": {
      "prompt": "{{prompt}}",
      "negative_prompt": "{{input.negative}}",
      "width": "{{input.width}}",
      "height": "{{input.height}}",
      "steps": "{{input.steps}}",
      "seed": -1,
      "override_settings": { "sd_model_checkpoint": "{{model}}" }
    }
  },
  "response": { "type": "json", "results": [ { "from": "$.images[*]", "as": "base64", "mime": "image/png" } ] }
}
"""),
        new("ComfyUI (تصویر، گردش‌کار پیش‌فرض)", "http://127.0.0.1:8188", """
{
  "kind": "image",
  "_help": "Local ComfyUI, default text-to-image workflow. Use the port ComfyUI listens on (8188 or 8000).",
  "auth": { "type": "none" },
  "models": { "path": "/models/checkpoints", "method": "GET", "list": "$[*]" },
  "inputs": [
    { "id": "width", "label": "Width", "type": "number", "default": "512" },
    { "id": "height", "label": "Height", "type": "number", "default": "512" },
    { "id": "steps", "label": "Steps", "type": "number", "default": "20" },
    { "id": "negative", "label": "Negative prompt", "type": "text", "default": "text, watermark" }
  ],
  "request": {
    "method": "POST",
    "path": "/prompt",
    "body": {
      "prompt": {
        "3": { "class_type": "KSampler", "inputs": { "seed": "{{seed}}", "steps": "{{input.steps}}", "cfg": 8, "sampler_name": "euler", "scheduler": "normal", "denoise": 1, "model": ["4", 0], "positive": ["6", 0], "negative": ["7", 0], "latent_image": ["5", 0] } },
        "4": { "class_type": "CheckpointLoaderSimple", "inputs": { "ckpt_name": "{{model}}" } },
        "5": { "class_type": "EmptyLatentImage", "inputs": { "width": "{{input.width}}", "height": "{{input.height}}", "batch_size": 1 } },
        "6": { "class_type": "CLIPTextEncode", "inputs": { "text": "{{prompt}}", "clip": ["4", 1] } },
        "7": { "class_type": "CLIPTextEncode", "inputs": { "text": "{{input.negative}}", "clip": ["4", 1] } },
        "8": { "class_type": "VAEDecode", "inputs": { "samples": ["3", 0], "vae": ["4", 2] } },
        "9": { "class_type": "SaveImage", "inputs": { "filename_prefix": "AiChat", "images": ["8", 0] } }
      }
    }
  },
  "job": {
    "id": "$.prompt_id",
    "cancel": { "method": "POST", "path": "/interrupt" },
    "poll": { "method": "GET", "path": "/history/{{job}}", "intervalSec": 2, "timeoutSec": 600 },
    "response": {
      "type": "json",
      "results": [
        { "from": "$.*.outputs.*.images[*]", "as": "url", "urlTemplate": "/view?filename={{item.filename|url}}&subfolder={{item.subfolder|url}}&type={{item.type|url}}" }
      ]
    }
  }
}
"""),
        new("ComfyUI: Wan 2.2 (ویدیو)", "http://127.0.0.1:8188", """
{
  "kind": "video",
  "_help": "Local ComfyUI, Wan 2.2 5B text-to-video. The model box is the diffusion model file; needs several minutes on a mid-range GPU. Use the port ComfyUI listens on.",
  "auth": {
    "type": "none"
  },
  "models": {
    "path": "/models/diffusion_models",
    "method": "GET",
    "list": "$[*]"
  },
  "inputs": [
    {
      "id": "width",
      "label": "Width",
      "type": "number",
      "default": "608"
    },
    {
      "id": "height",
      "label": "Height",
      "type": "number",
      "default": "384"
    },
    {
      "id": "length",
      "label": "Frames (121 = 5 s at 24 fps)",
      "type": "number",
      "default": "121"
    },
    {
      "id": "fps",
      "label": "FPS",
      "type": "number",
      "default": "24"
    },
    {
      "id": "steps",
      "label": "Steps",
      "type": "slider",
      "min": 10,
      "max": 50,
      "step": 1,
      "default": "20"
    },
    {
      "id": "cfg",
      "label": "CFG",
      "type": "slider",
      "min": 1,
      "max": 10,
      "step": 0.5,
      "default": "5"
    },
    {
      "id": "negative",
      "label": "Negative prompt",
      "type": "text",
      "default": "色调艳丽，过曝，静态，细节模糊不清，字幕，风格，作品，画作，画面，静止，整体发灰，最差质量，低质量，JPEG压缩残留，丑陋的，残缺的，多余的手指，画得不好的手部，画得不好的脸部，畸形的，毁容的，形态畸形的肢体，手指融合，静止不动的画面，杂乱的背景，三条腿，背景人很多，倒着走"
    },
    {
      "id": "clip",
      "label": "CLIP file",
      "type": "text",
      "default": "umt5_xxl_fp8_e4m3fn_scaled.safetensors"
    },
    {
      "id": "vae",
      "label": "VAE file",
      "type": "text",
      "default": "wan2.2_vae.safetensors"
    }
  ],
  "request": {
    "method": "POST",
    "path": "/prompt",
    "body": {
      "prompt": {
        "3": {
          "inputs": {
            "seed": "{{seed}}",
            "steps": "{{input.steps}}",
            "cfg": "{{input.cfg}}",
            "sampler_name": "uni_pc",
            "scheduler": "simple",
            "denoise": 1,
            "model": [
              "48",
              0
            ],
            "positive": [
              "6",
              0
            ],
            "negative": [
              "7",
              0
            ],
            "latent_image": [
              "55",
              0
            ]
          },
          "class_type": "KSampler"
        },
        "6": {
          "inputs": {
            "text": "{{prompt}}",
            "clip": [
              "38",
              0
            ]
          },
          "class_type": "CLIPTextEncode"
        },
        "7": {
          "inputs": {
            "text": "{{input.negative}}",
            "clip": [
              "38",
              0
            ]
          },
          "class_type": "CLIPTextEncode"
        },
        "8": {
          "inputs": {
            "samples": [
              "3",
              0
            ],
            "vae": [
              "39",
              0
            ]
          },
          "class_type": "VAEDecode"
        },
        "37": {
          "inputs": {
            "unet_name": "{{model}}",
            "weight_dtype": "default"
          },
          "class_type": "UNETLoader"
        },
        "38": {
          "inputs": {
            "clip_name": "{{input.clip}}",
            "type": "wan",
            "device": "default"
          },
          "class_type": "CLIPLoader"
        },
        "39": {
          "inputs": {
            "vae_name": "{{input.vae}}"
          },
          "class_type": "VAELoader"
        },
        "48": {
          "inputs": {
            "shift": 8,
            "model": [
              "37",
              0
            ]
          },
          "class_type": "ModelSamplingSD3"
        },
        "55": {
          "inputs": {
            "width": "{{input.width}}",
            "height": "{{input.height}}",
            "length": "{{input.length}}",
            "batch_size": 1,
            "vae": [
              "39",
              0
            ]
          },
          "class_type": "Wan22ImageToVideoLatent"
        },
        "57": {
          "inputs": {
            "fps": "{{input.fps}}",
            "bit_depth": "auto",
            "color_space": "sRGB",
            "codec": "none",
            "images": [
              "8",
              0
            ]
          },
          "class_type": "CreateVideo"
        },
        "58": {
          "inputs": {
            "filename_prefix": "video/AiChat",
            "format": "auto",
            "format.codec": "auto",
            "codec": "auto",
            "video": [
              "57",
              0
            ]
          },
          "class_type": "SaveVideo"
        }
      }
    }
  },
  "job": {
    "id": "$.prompt_id",
    "cancel": { "method": "POST", "path": "/interrupt" },
    "poll": {
      "method": "GET",
      "path": "/history/{{job}}",
      "intervalSec": 5,
      "timeoutSec": 3600,
      "statusPath": "$.*.status.status_str",
      "done": [
        "success"
      ],
      "failed": [
        "error"
      ],
      "errorPath": "$.*.status.messages"
    },
    "response": {
      "type": "json",
      "results": [
        {
          "from": "$.*.outputs.*.images[*]",
          "as": "url",
          "urlTemplate": "/view?filename={{item.filename|url}}&subfolder={{item.subfolder|url}}&type={{item.type|url}}"
        }
      ]
    }
  }
}
"""),
        new("ارسال فایل (ویدیو / صدا / JSON / هر فایل) به API", "https://api.example.com/v1", """
{
  "kind": "file",
  "_help": "Template for APIs that take a file upload. Attach any file (video, audio, JSON, zip, ...) to the message. {{file1_*}} = first attached file, {{video1_*}} = first video, {{audio1_*}} = first audio; _base64, _mime, _name, _dataurl and _text (the content of a text / JSON file) are available.",
  "auth": { "type": "bearer" },
  "allowEmptyPrompt": true,
  "request": {
    "method": "POST",
    "path": "/upload",
    "bodyType": "multipart",
    "body": {
      "file": { "file": "{{file1_base64}}", "mime": "{{file1_mime}}", "filename": "{{file1_name}}" },
      "note": "{{prompt}}"
    }
  },
  "response": { "type": "json", "text": "$.message", "results": [ { "from": "$.url", "as": "url" } ] }
}
"""),
        new("کار ناهمزمان عمومی (ویدیو / سه‌بعدی)", "https://api.example.com/v1", """
{
  "kind": "video",
  "_help": "Edit the paths and field names to match your service. Submit a job, poll its status, then download the file.",
  "auth": { "type": "bearer" },
  "models": { "static": ["model-name"] },
  "inputs": [
    { "id": "duration", "label": "Duration (s)", "type": "number", "default": "5" }
  ],
  "request": {
    "method": "POST",
    "path": "/generations",
    "body": { "model": "{{model}}", "prompt": "{{prompt}}", "duration": "{{input.duration}}", "image": "{{image_dataurl}}" }
  },
  "job": {
    "id": "$.id",
    "poll": {
      "method": "GET",
      "path": "/generations/{{job}}",
      "intervalSec": 5,
      "timeoutSec": 900,
      "statusPath": "$.status",
      "done": ["succeeded", "completed"],
      "failed": ["failed", "error", "canceled"],
      "errorPath": "$.error"
    },
    "response": {
      "type": "json",
      "results": [ { "from": "$.output.url", "as": "url", "mime": "video/mp4" } ]
    }
  }
}
""")
    };
}
